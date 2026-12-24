using Review.Api.Requests;
using Microsoft.EntityFrameworkCore;

namespace Review.Api.Infrastructure.Persistance.InboxDbContext.Configurations;

/// <summary>Defines local identity, deduplication and concurrency guarantees.</summary>
internal static class ModelConfiguration
{
    /// <summary>Configures constraints before EF generates the schema.</summary>
    /// <param name="modelBuilder">Host model.</param>
    internal static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ReviewRequest>().Property(r => r.Revision).IsConcurrencyToken();
        modelBuilder.Entity<ReviewRequest>().HasIndex(r => r.Workflow).IsUnique();
        modelBuilder.Entity<ReviewRequest>().HasIndex(r => r.Received);
        modelBuilder.Entity<Change>().HasIndex(c => c.RequestId);
        modelBuilder.Entity<Notice>().HasIndex(n => new { n.RequestId, n.Recipient, n.Cycle }).IsUnique();
    }
}
