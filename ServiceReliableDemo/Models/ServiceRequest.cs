using System.ComponentModel.DataAnnotations;

public class ServiceRequest
{
    [Key]
    public Guid Id { get; set; }

    [MaxLength(256)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(64)]
    public string Status { get; set; } = "New";

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}