using Microsoft.EntityFrameworkCore;

public class ServiceRequestService
{
    private readonly AppDbContext _db;
    private readonly ILogger<ServiceRequestService> _logger;

    public ServiceRequestService(AppDbContext db, ILogger<ServiceRequestService> logger)
    {
        _db = db;
        _logger = logger;
    }

    // First transition: only perform the DB change in a transaction.
    public async Task UpdateServiceRequestAsync(Guid id, Action<ServiceRequest> apply)
    {
        _logger.LogDebug("Starting update for ServiceRequest {Id}", id);
        
        await using var tx = await _db.Database.BeginTransactionAsync();
        _logger.LogDebug("Transaction started for ServiceRequest {Id}", id);

        var entity = await _db.ServiceRequests.FirstOrDefaultAsync(x => x.Id == id);
        if (entity is null)
        {
            _logger.LogInformation("Creating new ServiceRequest {Id}", id);
            entity = new ServiceRequest { Id = id };
            _db.ServiceRequests.Add(entity);
        }
        else
        {
            _logger.LogDebug("Updating existing ServiceRequest {Id}", id);
        }

        _logger.LogDebug("Applying changes to ServiceRequest {Id}", id);
        apply(entity);
        
        _logger.LogDebug("Saving changes for ServiceRequest {Id}", id);
        await _db.SaveChangesAsync();

        _logger.LogDebug("Committing transaction for ServiceRequest {Id}", id);
        await tx.CommitAsync();
        
        _logger.LogInformation("Successfully updated ServiceRequest {Id}. Title: {Title}, Status: {Status}", 
            id, entity.Title, entity.Status);
        // Do NOT call Redis/REST here. The projector will pick up the change and handle retries.
    }
}