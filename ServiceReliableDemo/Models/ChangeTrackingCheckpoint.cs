using System.ComponentModel.DataAnnotations;

public class ChangeTrackingCheckpoint
{
    [Key]
    public int Id { get; set; }

    // e.g., "dbo.ServiceRequests"
    [MaxLength(256)]
    public string TableName { get; set; } = string.Empty;

    // Last processed SYS_CHANGE_VERSION for this table
    public long LastVersion { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}