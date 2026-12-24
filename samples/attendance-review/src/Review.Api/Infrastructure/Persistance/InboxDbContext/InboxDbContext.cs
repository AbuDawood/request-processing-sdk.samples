using Review.Api.Requests;
using Microsoft.EntityFrameworkCore;
using Review.Api.Infrastructure.Persistance.InboxDbContext.Configurations;

namespace Review.Api.Infrastructure.Persistance.InboxDbContext;

/// <summary>Owns only the Inbox SQLite database.</summary>
/// <param name="options">Run-specific database connection.</param>
public sealed class InboxDbContext(DbContextOptions<InboxDbContext> options) : DbContext(options)
{
    /// <summary>Local review request records.</summary>
    public DbSet<ReviewRequest> ReviewRequests => Set<ReviewRequest>();
    /// <summary>Local change records.</summary>
    public DbSet<Change> History => Set<Change>();
    /// <summary>Local delivery records.</summary>
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    /// <summary>Local notice records.</summary>
    public DbSet<Notice> Notices => Set<Notice>();

    /// <summary>Applies the host's local constraints.</summary>
    /// <param name="modelBuilder">Model being configured.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder) => ModelConfiguration.Apply(modelBuilder);
}
