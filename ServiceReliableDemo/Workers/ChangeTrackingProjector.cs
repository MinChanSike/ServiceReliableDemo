using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

public class ChangeTrackingProjector : BackgroundService {
    private readonly IServiceProvider _sp;
    private readonly ILogger<ChangeTrackingProjector> _logger;
    private readonly string _tableName = "dbo.ServiceRequests";
    private const int BatchSize = 200;

    public ChangeTrackingProjector(IServiceProvider sp, ILogger<ChangeTrackingProjector> logger) {
        _sp = sp;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        _logger.LogInformation("ChangeTracking projector started for {Table}", _tableName);

        while (!stoppingToken.IsCancellationRequested) {
            try {
                using var scope = _sp.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var redisMux = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>();
                var http = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("ExternalApi");

                var connStr = db.Database.GetConnectionString()!;
                // Ensure checkpoint row
                var checkpoint = await db.ChangeTrackingCheckpoints
                    .SingleOrDefaultAsync(x => x.TableName == _tableName, stoppingToken);

                if (checkpoint == null) {
                    var current = await GetCurrentVersionAsync(connStr, stoppingToken);
                    checkpoint = new ChangeTrackingCheckpoint {
                        TableName = _tableName,
                        LastVersion = current, // start from “now” to avoid backfill; set to 0 if you want full replay
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    db.ChangeTrackingCheckpoints.Add(checkpoint);
                    await db.SaveChangesAsync(stoppingToken);
                    _logger.LogInformation("Initialized checkpoint for {Table} at version {Version}", _tableName, current);
                }

                // Validate retention
                var minValid = await GetMinValidVersionAsync(connStr, _tableName, stoppingToken);
                if (checkpoint.LastVersion < minValid) {
                    _logger.LogWarning("Checkpoint {Last} is older than CT min valid {Min}. Resetting to {Min}. Increase CHANGE_RETENTION to avoid gaps.",
                        checkpoint.LastVersion, minValid, minValid);
                    checkpoint.LastVersion = minValid;
                    checkpoint.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(stoppingToken);
                }

                var currentVersion = await GetCurrentVersionAsync(connStr, stoppingToken);
                if (checkpoint.LastVersion >= currentVersion) {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    continue;
                }

                var processedAny = false;
                var changes = await GetChangesAsync(connStr, checkpoint.LastVersion, BatchSize, stoppingToken);

                foreach (var change in changes) {
                    stoppingToken.ThrowIfCancellationRequested();

                    var id = change.Id;
                    var changeVersion = change.SysChangeVersion;
                    var op = change.SysChangeOperation; // 'I','U','D'

                    // Upsert/delete cache in Redis
                    var redisKey = $"ServiceRequests:{id:N}";
                    var redisDb = redisMux.GetDatabase();

                    // Use an idempotency key: combine table + id + changeVersion
                    var idempotencyKey = $"{_tableName}:{id:N}:{changeVersion}";

                    try {
                        if (op == 'D') {
                            // Cache delete
                            await Retry(async () => {
                                await redisDb.KeyDeleteAsync(redisKey);
                            }, stoppingToken);

                            // External REST delete (idempotent)
                            await Retry(async () => {
                                _logger.LogInformation("Projecting Delete for Id {Id} (v{Ver})", id, changeVersion);
                                var req = new HttpRequestMessage(HttpMethod.Delete, $"ext-service/{id}");
                                req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
                                var resp = await http.SendAsync(req, stoppingToken);
                                if (!resp.IsSuccessStatusCode && resp.StatusCode != System.Net.HttpStatusCode.NotFound) {
                                    throw new HttpRequestException($"Delete failed: {(int)resp.StatusCode} {resp.ReasonPhrase}");
                                }
                            }, stoppingToken);
                        } else {
                            // Upsert to cache
                            var json = System.Text.Json.JsonSerializer.Serialize(new {
                                change.Entity!.Id,
                                change.Entity.Title,
                                change.Entity.Status,
                                change.Entity.UpdatedAt
                            });

                            await Retry(async () => {
                                await redisDb.StringSetAsync(redisKey, json);
                            }, stoppingToken);

                            // External REST upsert (idempotent)
                            await Retry(async () => {
                                _logger.LogInformation("Projecting {Op} for Id {Id} (v{Ver})", op == 'I' ? "Insert" : "Update", id, changeVersion);
                                var method = op == 'I' ? HttpMethod.Post : HttpMethod.Put;
                                var req = new HttpRequestMessage(method, $"ext-service/{id}") {
                                    Content = JsonContent.Create(change.Entity)
                                };
                                req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
                                var resp = await http.SendAsync(req, stoppingToken);
                                resp.EnsureSuccessStatusCode();
                            }, stoppingToken);                                                             
                        }

                        // Advance checkpoint only after both side effects succeeded
                        checkpoint.LastVersion = changeVersion;
                        checkpoint.UpdatedAt = DateTimeOffset.UtcNow;
                        await db.SaveChangesAsync(stoppingToken);
                        processedAny = true;
                    } catch (Exception ex) {
                        _logger.LogError(ex, "Failed processing change version {Version} for {Id}. Will retry later.", changeVersion, id);
                        // Stop processing further; retry on next loop to preserve ordering/consistency.
                        processedAny = false;
                        break;
                    }
                }

                if (!processedAny) {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
            } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                // shutting down
            } catch (Exception ex) {
                _logger.LogError(ex, "Projector loop error. Backing off.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private static async Task Retry(Func<Task> task, CancellationToken ct, int maxAttempts = 6, int baseDelayMs = 200) {
        var attempt = 0;
        Exception? last = null;
        while (attempt++ < maxAttempts && !ct.IsCancellationRequested) {
            try {
                await task();
                return;
            } catch (Exception ex) when (attempt < maxAttempts) {
                last = ex;
                var delay = TimeSpan.FromMilliseconds(baseDelayMs * Math.Pow(2, attempt - 1));
                await Task.Delay(delay, ct);
            }
        }
        throw last ?? new Exception("Retry failed");
    }

    private static async Task<long> GetCurrentVersionAsync(string connStr, CancellationToken ct) {
        await using var conn = new SqlConnection(connStr);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT CHANGE_TRACKING_CURRENT_VERSION()", conn);
        var v = await cmd.ExecuteScalarAsync(ct);

        if (v == null || v == DBNull.Value) {
            throw new InvalidOperationException("Change tracking is not enabled on this database.");
        }

        return Convert.ToInt64(v);
    }

    private static async Task<long> GetMinValidVersionAsync(string connStr, string tableName, CancellationToken ct) {
        await using var conn = new SqlConnection(connStr);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(@tbl))", conn);
        cmd.Parameters.AddWithValue("@tbl", tableName);
        var v = await cmd.ExecuteScalarAsync(ct);

        if (v == null || v == DBNull.Value) {
            //throw new InvalidOperationException($"Change tracking is not enabled for table '{tableName}' or table does not exist.");
            return 0;
        }

        return Convert.ToInt64(v);
    }

    private static async Task<List<ChangeRow>> GetChangesAsync(string connStr, long lastVersion, int batchSize, CancellationToken ct) {
        var list = new List<ChangeRow>();
        var sql = @"
            SELECT TOP (@batchSize)
                ct.SYS_CHANGE_VERSION,
                ct.SYS_CHANGE_OPERATION,
                ct.Id,
                sr.Id AS SR_Id,
                sr.Title,
                sr.Status,
                sr.UpdatedAt
            FROM CHANGETABLE(CHANGES dbo.ServiceRequests, @lastVersion) AS ct
            LEFT JOIN dbo.ServiceRequests AS sr ON sr.Id = ct.Id
            ORDER BY ct.SYS_CHANGE_VERSION ASC;";

        await using var conn = new SqlConnection(connStr);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@batchSize", batchSize);
        cmd.Parameters.AddWithValue("@lastVersion", lastVersion);

        await using var rdr = await cmd.ExecuteReaderAsync(ct);
        while (await rdr.ReadAsync(ct)) {
            var changeVersion = rdr.GetInt64(0);
            var opChar = rdr.GetString(1).Trim()[0]; // 'I','U','D'
            var id = rdr.GetGuid(2);

            ServiceRequest? entity = null;
            if (!rdr.IsDBNull(3)) // SR_Id not null => not a delete
            {
                entity = new ServiceRequest {
                    Id = rdr.GetGuid(3),
                    Title = rdr.IsDBNull(4) ? "" : rdr.GetString(4),
                    Status = rdr.IsDBNull(5) ? "" : rdr.GetString(5),
                    UpdatedAt = rdr.IsDBNull(6) ? DateTimeOffset.MinValue : rdr.GetDateTimeOffset(6)
                };
            }

            list.Add(new ChangeRow {
                SysChangeVersion = changeVersion,
                SysChangeOperation = opChar,
                Id = id,
                Entity = entity
            });
        }

        return list;
    }

    private sealed class ChangeRow {
        public long SysChangeVersion { get; set; }
        public char SysChangeOperation { get; set; }
        public Guid Id { get; set; }
        public ServiceRequest? Entity { get; set; }
    }
}