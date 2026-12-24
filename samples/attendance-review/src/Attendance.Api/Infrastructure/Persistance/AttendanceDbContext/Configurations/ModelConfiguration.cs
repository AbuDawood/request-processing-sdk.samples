using Attendance.Api.Movements;
using Attendance.Api.Simulation;
using Microsoft.EntityFrameworkCore;

namespace Attendance.Api.Infrastructure.Persistance.AttendanceDbContext.Configurations;

/// <summary>Defines local identity, deduplication and concurrency guarantees.</summary>
internal static class ModelConfiguration
{
    /// <summary>Configures constraints before EF generates the schema.</summary>
    /// <param name="modelBuilder">Host model.</param>
    internal static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Movement>().HasKey(m => m.Sequence);
        modelBuilder.Entity<Movement>().HasIndex(m => m.Id).IsUnique();
        modelBuilder.Entity<Movement>().HasIndex(m => m.DecisionKey).IsUnique();
        modelBuilder.Entity<Movement>().Property(m => m.Revision).IsConcurrencyToken();
        modelBuilder.Entity<Publication>().HasIndex(p => new { p.Status, p.Next });
        modelBuilder.Entity<SimulationRun>().Property(r => r.State).IsConcurrencyToken();
    }
}
