using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Serilog;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

// Configure Serilog as early as possible
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .CreateLogger();

// Add Serilog as the logging provider
builder.Host.UseSerilog();

// Configuration
builder.Services.Configure<ExternalOptions>(builder.Configuration.GetSection("External"));
builder.Services.Configure<RedisOptions>(builder.Configuration.GetSection("Redis"));

builder.Services.AddDbContext<AppDbContext>(opt => {
    opt.UseSqlServer(builder.Configuration.GetConnectionString("Sql"));
});

builder.Services.AddHttpClient("ExternalApi", (sp, http) => {
    var opts = sp.GetRequiredService<IOptions<ExternalOptions>>().Value;
    http.BaseAddress = new Uri(opts.BaseUrl);
    http.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddSingleton<IConnectionMultiplexer>(sp => {
    var opts = sp.GetRequiredService<IOptions<RedisOptions>>().Value;
    return ConnectionMultiplexer.Connect(opts.Configuration);
});

builder.Services.AddScoped<ServiceRequestService>();
builder.Services.AddHostedService<ChangeTrackingProjector>();

var app = builder.Build();

// Ensure EF Core tables exist (NOTE: this does not enable SQL Server Change Tracking itself)
using (var scope = app.Services.CreateScope()) {
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
}

// Example minimal API to demonstrate the "first transition" (DB update) only.
app.MapPost("/service-requests/{id:guid}/update", async (Guid id, UpdateDto dto, ServiceRequestService svc) => {
    await svc.UpdateServiceRequestAsync(id, sr => {
        sr.Title = dto.Title ?? sr.Title;
        sr.Status = dto.Status ?? sr.Status;
        sr.UpdatedAt = DateTimeOffset.UtcNow;
    });
    return Results.Accepted(); // side effects happen asynchronously via projector
});

try {
    Log.Information("Starting ServiceReliableDemo application");
    app.Run();
} catch (Exception ex) {
    Log.Fatal(ex, "Application terminated unexpectedly");
} finally {
    Log.CloseAndFlush();
}

public record UpdateDto(string? Title, string? Status);

public class ExternalOptions {
    public string BaseUrl { get; set; } = "https://example-remote/";
}

public class RedisOptions {
    public string Configuration { get; set; } = "localhost:6379";
}