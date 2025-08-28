using Microsoft.EntityFrameworkCore;

public class AppDbContext : DbContext
{
    public DbSet<ServiceRequest> ServiceRequests => Set<ServiceRequest>();
    public DbSet<ChangeTrackingCheckpoint> ChangeTrackingCheckpoints => Set<ChangeTrackingCheckpoint>();

    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ServiceRequest>(b =>
        {
            b.ToTable("ServiceRequests", "dbo");
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).HasMaxLength(256);
            b.Property(x => x.Status).HasMaxLength(64);
            b.Property(x => x.UpdatedAt);
        });

        modelBuilder.Entity<ChangeTrackingCheckpoint>(b =>
        {
            b.ToTable("ChangeTrackingCheckpoints", "dbo");
            b.HasIndex(x => x.TableName).IsUnique();
        });
    }
}