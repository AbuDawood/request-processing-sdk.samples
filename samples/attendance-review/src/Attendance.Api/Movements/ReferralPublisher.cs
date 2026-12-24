using System.Text.Json;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;
using Attendance.Api.Simulation;
using AttendanceSample;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using static Attendance.Api.Movements.MovementService;

namespace Attendance.Api.Movements;

/// <summary>Resumes unsent referrals and tolerates a crash between send and marking sent.</summary>
/// <param name="factory">Owner outbox connection.</param>
/// <param name="bus">Durable sender for the SQLite queue.</param>
/// <param name="demo">Live producer grant checked again before relay.</param>
/// <param name="faults">Local transport fault controls.</param>
/// <param name="logger">Reports transport failures without movement evidence.</param>
internal sealed class ReferralPublisher(IDbContextFactory<AttendanceDbContext> factory, IMessageBus bus,
    DemoTrust demo, Faults faults, ILogger<ReferralPublisher> logger) : BackgroundService
{
    /// <summary>Dispatches committed rows in order with three bounded retries.</summary>
    /// <param name="stoppingToken">Host lifetime.</param>
    /// <returns>Completion at shutdown.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(125));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (faults.Hold)
                continue;
            await using var db = factory.CreateDbContext();
            var now = Now;
            // A failed or delayed send blocks only later copies for this movement.
            var rows = await db.Publications.Where(p => (p.Status == "Pending" || p.Status == "WaitingRetry") &&
                    p.Next <= now && !db.Publications.Any(prior =>
                        prior.MovementId == p.MovementId && prior.Id < p.Id && prior.Status != "Sent"))
                .OrderBy(p => p.Id).Take(50).ToListAsync(stoppingToken);
            foreach (var row in rows)
            {
                var referral = JsonSerializer.Deserialize<Referral>(row.Payload)!;
                if (faults.HoldUpdates && referral.Revision > 1)
                    continue;
                row.Attempts++;
                try
                {
                    if (faults.FailSend || (referral.Scenario == "send-retry" && row.Attempts == 1))
                        throw new IOException("Simulated send failure");
                    // The conflict scenario changes only the second delivery. The retained original stays intact.
                    if (referral.Scenario == "conflict" &&
                        await db.Publications.AnyAsync(p => p.MovementId == row.MovementId && p.Id < row.Id, stoppingToken))
                        referral = referral with
                        {
                            Employee = "changed"
                        };
                    demo.Trust.Demand(demo.Publish);
                    await bus.SendAsync(referral, new DeliveryOptions { CorrelationId = referral.Correlation.ToString() });
                    row.Status = "Sent";
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Dispatch attempt {Attempt} failed for {Id} ({Category})",
                        row.Attempts, row.MovementId, error.GetType().Name);
                    row.Status = row.Attempts >= 4 ? "Failed" : "WaitingRetry";
                    row.Next = Now + (row.Attempts switch
                    {
                        1 => 5000,
                        2 => 15000,
                        _ => 30000
                    });
                }
            }
            await db.SaveChangesAsync(stoppingToken);
        }
    }
}
