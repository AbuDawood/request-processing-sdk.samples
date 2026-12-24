using Attendance.Api.Movements;
using Attendance.Api.Simulation;
using Microsoft.EntityFrameworkCore;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext.Configurations;

namespace Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;

/// <summary>Owns only the Attendance SQLite database.</summary>
/// <param name="options">Run-specific database connection.</param>
public sealed class AttendanceDbContext(DbContextOptions<AttendanceDbContext> options) : DbContext(options)
{
    /// <summary>Local movement records.</summary>
    public DbSet<Movement> Movements => Set<Movement>();
    /// <summary>Local attendance day records.</summary>
    public DbSet<AttendanceDay> AttendanceDays => Set<AttendanceDay>();
    /// <summary>Local publication records.</summary>
    public DbSet<Publication> Publications => Set<Publication>();
    /// <summary>Local simulation run records.</summary>
    public DbSet<SimulationRun> SimulationRuns => Set<SimulationRun>();

    /// <summary>Applies the host's local constraints.</summary>
    /// <param name="modelBuilder">Model being configured.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder) => ModelConfiguration.Apply(modelBuilder);
}
