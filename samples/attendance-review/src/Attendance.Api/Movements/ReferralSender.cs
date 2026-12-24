using System.Data.Common;
using System.Text.Json;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;
using Attendance.Api.Simulation;
using AttendanceSample;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RequestProcessing.Core.RemoteCapability;

namespace Attendance.Api.Movements;

/// <summary>Authenticated publication history for one movement, independent of delivery order.</summary>
/// <param name="First">Original referral that determines the reviewer and causal message.</param>
/// <param name="Copy">Exact retained snapshot for the requested logical message.</param>
/// <param name="CurrentRevision">Latest committed movement revision offered for review.</param>
internal sealed record ReferralEvidence(Referral First, Referral Copy, int CurrentRevision);

/// <summary>Retains the original referral in the owner's transaction and serves the independent authenticated lookup.</summary>
/// <param name="db">Scoped Attendance store shared with the caller for publication.</param>
/// <param name="demo">Enrolled owner and its fixed publication grant.</param>
internal sealed class ReferralSender(AttendanceDbContext db, DemoTrust demo) :
    IRemoteSender<Referral>, IRemoteHandler<Guid, ReferralEvidence>
{
    /// <summary>Registers publication and original lookup as different operations with separate grants.</summary>
    /// <param name="service">The enrolled Attendance referral service.</param>
    internal static void Declare(RemoteService service)
    {
        service.Publishes<Referral, ReferralSender>("presence.referred", 1, RestOperation.Referral);
        service.Query<Guid, ReferralEvidence, ReferralSender>("presence.original", 1, RestOperation.Selected);
    }

    private static RemotePublication Coordinates(Referral referral) =>
        new(referral.Message, referral.Id.ToString("N"),
            FormattableString.Invariant($"movement.{referral.Id:N}.{referral.Revision}"),
            referral.Id.ToString("N"), referral.Correlation.ToString("N"));

    /// <summary>Resolves the declared publisher from the active generator scope before enlisting.</summary>
    /// <param name="services">The exact owner scope, including its SQLite context.</param>
    /// <param name="referral">Versioned movement snapshot.</param>
    /// <param name="token">Cancels staging before the caller's commit.</param>
    /// <returns>Completion after staging only.</returns>
    internal static Task QueueAsync(IServiceProvider services, Referral referral, CancellationToken token)
    {
        var db = services.GetRequiredService<AttendanceDbContext>();
        var tx = db.Database.CurrentTransaction ?? throw new RemoteFailure(RemoteError.Invalid);
        return Resolve(services).StageAsync(referral, Coordinates(referral), tx.GetDbTransaction(), token);
    }

    private static IRemoteSender<Referral> Resolve(IServiceProvider services)
    {
        var host = services.GetRequiredService<DemoTrust>();
        return services.GetRequiredService<RemoteCatalogue>().Publisher<Referral>(
            services, host.Trust, DemoTrust.Application, DemoTrust.Referrals, host.Publish.Operation, host.Publish.Version);
    }

    /// <summary>Stages the pending obligation and original together without sending or committing.</summary>
    /// <param name="input">Owner's original snapshot.</param>
    /// <param name="publication">Stable key, message and causal identities.</param>
    /// <param name="transaction">The generator's current SQLite transaction.</param>
    /// <param name="cancellationToken">Cancels before changing the local unit.</param>
    /// <returns>Completion after adding the pending row to the caller's unit.</returns>
    public Task StageAsync(Referral input, RemotePublication publication, DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        demo.Trust.Demand(demo.Publish);
        if (input.Source != DemoTrust.Application || input.Id == Guid.Empty || input.Correlation == Guid.Empty ||
            input.Revision < 1 || Coordinates(input) != publication ||
            !ReferenceEquals(db.Database.CurrentTransaction?.GetDbTransaction(), transaction) ||
            !ReferenceEquals(db.Database.GetDbConnection(), transaction.Connection))
            throw new RemoteFailure(RemoteError.Invalid);
        db.Publications.Add(new Publication
        {
            MovementId = input.Id,
            Payload = JsonSerializer.Serialize(input),
            Next = MovementService.Now
        });
        return Task.CompletedTask;
    }

    /// <summary>Verifies the first referral, exact logical copy and current review revision together.</summary>
    /// <param name="input">Logical message requested by the enrolled Inbox.</param>
    /// <param name="call">Authenticated lookup coordinates.</param>
    /// <param name="cancellationToken">Cancels the read independently of the listener.</param>
    /// <returns>Authoritative assignment and revision, regardless of relay progress.</returns>
    public async Task<ReferralEvidence> HandleAsync(Guid input, RemoteInvocation call, CancellationToken cancellationToken)
    {
        demo.Trust.Demand(demo.Publish);
        var request = call.Call;
        if (call.Caller != new RemoteCaller(demo.Trust.Environment, demo.Trust.Server, DemoTrust.Application, DemoTrust.Referrals, "presence.original", 1)
            || !Guid.TryParseExact(request.Subject, "N", out var movement) || movement == Guid.Empty ||
            input == Guid.Empty || request.OperationId != input || request.IdempotencyKey != input.ToString("N") ||
            request.Cause != request.Subject)
            throw new RemoteFailure(RemoteError.Forbidden);

        // One SQLite statement observes the movement and all committed versions together. A final
        // owner decision advances the movement once more, but never creates a new referral.
        var rows = await (from p in db.Publications
                          join m in db.Movements on p.MovementId equals m.Id
                          where p.MovementId == movement
                          orderby p.Id
                          select new
                          {
                              p.Payload,
                              m.Manager,
                              m.Correlation,
                              Current = m.Revision - m.Effects
                          })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            throw new RemoteFailure(RemoteError.Pending);

        var owner = rows[0];
        var copies = rows.Select(row => JsonSerializer.Deserialize<Referral>(row.Payload)!).ToArray();
        var first = copies[0];
        if (first.Id != movement || first.Source != DemoTrust.Application || first.Revision != 1 ||
            first.Manager != owner.Manager || first.Correlation != owner.Correlation ||
            first.Correlation.ToString("N") != request.Correlation ||
            copies.Any(c => c.Message == Guid.Empty || c.Revision < 1 || c.Revision > owner.Current ||
                c with
                {
                    Message = first.Message,
                    Revision = 1,
                    Manager = first.Manager
                } != first) ||
            copies.Select(c => c.Revision).Distinct().Count() != owner.Current ||
            copies.GroupBy(c => c.Revision).Any(g => g.Any(c => c.Manager != g.First().Manager)) ||
            copies.GroupBy(c => c.Message).Any(g => g.Any(c => c != g.First())))
            throw new RemoteFailure(RemoteError.Conflict);

        var copy = copies.FirstOrDefault(c => c.Message == input) ?? throw new RemoteFailure(RemoteError.Pending);
        demo.Trust.Demand(demo.Publish);
        return new(first, copy, owner.Current);
    }

    /// <summary>Checks actual staging, refusal of an unrelated transaction and rollback from a fresh scope.</summary>
    /// <param name="services">The enrolled Attendance application's service root.</param>
    /// <param name="token">Cancels the isolated qualification.</param>
    /// <returns>Completion once the movement, day and publication have all disappeared.</returns>
    internal static async Task VerifyRollbackAsync(IServiceProvider services, CancellationToken token)
    {
        await using var owner = services.CreateAsyncScope();
        var db = owner.ServiceProvider.GetRequiredService<AttendanceDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var run = new SimulationRun { Version = 1, Mode = "manual" };
        var sequence = (await db.Movements.MaxAsync(m => (long?)m.Sequence, token) ?? 0) + 1;
        await MovementService.CreateAsync(db, run, "approved", sequence,
            referral => QueueAsync(owner.ServiceProvider, referral, token));
        await db.SaveChangesAsync(token);
        var movement = db.Movements.Local.Single().Id;
        var row = await db.Publications.SingleAsync(p => p.MovementId == movement, token);
        var day = db.AttendanceDays.Local.Single().Id;
        var original = JsonSerializer.Deserialize<Referral>(row.Payload)!;
        if (row.Status != "Pending" || original.Id != row.MovementId ||
            !await db.Movements.AnyAsync(m => m.Id == original.Id, token) ||
            !await db.AttendanceDays.AnyAsync(d => d.Id == day, token))
            throw new InvalidOperationException("Incomplete staged movement.");

        await using var other = services.CreateAsyncScope();
        try
        {
            await Resolve(other.ServiceProvider).StageAsync(original, Coordinates(original), tx.GetDbTransaction(), token);
            throw new InvalidOperationException("A foreign scope accepted the owner's transaction.");
        }
        catch (RemoteFailure error) when (error.Error == RemoteError.Invalid) { }

        await tx.RollbackAsync(token);
        await using var check = services.CreateAsyncScope();
        var fresh = check.ServiceProvider.GetRequiredService<AttendanceDbContext>();
        if (await fresh.Movements.AnyAsync(m => m.Id == original.Id, token) ||
            await fresh.Publications.AnyAsync(p => p.MovementId == original.Id, token) ||
            await fresh.AttendanceDays.AnyAsync(d => d.Id == day, token))
            throw new InvalidOperationException("An owner's rolled back unit became visible.");
    }
}
