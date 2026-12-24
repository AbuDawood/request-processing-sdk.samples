using System.Text.Json;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;
using Attendance.Api.Simulation;
using Microsoft.EntityFrameworkCore;
using RequestProcessing.Core.RemoteCapability;

namespace Attendance.Api.Movements;

/// <summary>Owns the movement, provisional day total and idempotent final effect.</summary>
internal static class MovementService
{
    /// <summary>Current UTC clock for the local simulator.</summary>
    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Adds a movement and its referral intent in the generator's transaction.</summary>
    /// <param name="db">Attendance store.</param>
    /// <param name="run">Active configuration.</param>
    /// <param name="scenario">Weighted case selected for this sequence.</param>
    /// <param name="sequence">Unique employee suffix.</param>
    /// <param name="queue">Stages an enrolled publication within this movement's transaction.</param>
    /// <returns>Completion before the owner decides to commit.</returns>
    internal static async Task CreateAsync(AttendanceDbContext db, SimulationRun run, string scenario, long sequence,
        Func<Referral, Task> queue)
    {
        var automatic = run.Mode == "mixed" ? (sequence % 2 == 0 ? "automatic" : "manual") : run.Mode;
        var m = new Movement
        {
            Employee = $"{scenario}-employee-{sequence:D4}",
            Run = run.Id,
            Scenario = scenario,
            Subject = scenario == "self" ? "manager" : $"employee-{sequence}",
            Manager = scenario is "no-manager" or "concurrency" or "manager-added" ? null :
                scenario == "unknown" ? "unverified" : "manager",
            Kind = sequence % 2 == 1 ? "CheckIn" : "CheckOut",
            Mode = automatic,
            Created = Now,
            Delay = run.Delay,
            Version = run.Version,
            Expected = scenario == "rejected" ? "Rejected" :
                scenario is "unknown" or "self" or "failure" ? "Pending" : "Approved"
        };
        if (scenario is "normal" or "recorded-only")
        {
            m.Status = "Approved";
            m.Completed = Now;
            if (scenario == "recorded-only")
                m.Indicator = "Record only";
        }
        else if (scenario == "detection-failure")
        {
            m.Status = "Detecting";
            m.DetectAt = Now + 5000;
        }
        else
        {
            m.Status = "Pending";
            m.Indicator = "Synthetic device mismatch";
            var referral = new Referral("attendance", m.Id, Guid.NewGuid(), m.Correlation, m.Run,
                m.Employee, m.Subject, m.Organization, m.Manager, m.Kind, m.Revision,
                m.Scenario, m.Mode, m.Version, m.Created, m.Delay);
            await queue(referral);
            if (scenario == "duplicate")
            {
                await queue(referral);
                await queue(referral with
                {
                    Message = Guid.NewGuid()
                });
            }
            if (scenario == "conflict")
                await queue(referral);
            if (scenario is "stale" or "manager-added")
            {
                m.Revision++;
                await queue(referral with
                {
                    Message = Guid.NewGuid(),
                    Revision = 2,
                    Manager = "backup"
                });
                await queue(referral with
                {
                    Message = Guid.NewGuid()
                });
            }
        }
        db.Movements.Add(m);
        db.AttendanceDays.Add(new AttendanceDay { Id = Day(m), Counted = m.Status == "Detecting" ? 0 : 1 });
    }

    private static string Day(Movement m) =>
        $"{m.Subject}/{DateTimeOffset.FromUnixTimeMilliseconds(m.Created):yyyy-MM-dd}";

    /// <summary>Retries a technical detection without manufacturing a suspicious indicator.</summary>
    /// <param name="db">Store inside a write transaction.</param>
    internal static void Detect(AttendanceDbContext db)
    {
        var now = Now;
        foreach (var m in db.Movements.Where(m => m.DetectAt <= now).OrderBy(m => m.Sequence).Take(50).ToList())
        {
            m.Detections++;
            m.Status = "Approved";
            m.Completed = now;
            m.DetectAt = null;
            db.AttendanceDays.Find(Day(m))!.Counted++;
        }
    }

    /// <summary>Returns an authorized projection without the private decision or referral body.</summary>
    /// <param name="db">Movement store.</param>
    /// <param name="id">Movement key selected by the authenticated Inbox.</param>
    /// <param name="restricted">Whether the Inbox verified an administrator for this request.</param>
    /// <returns>Movement, day and referral evidence.</returns>
    internal static MovementView Observe(AttendanceDbContext db, Guid id, bool restricted)
    {
        var m = db.Movements.AsNoTracking().SingleOrDefault(m => m.Id == id)
            ?? throw new RemoteFailure(RemoteError.Forbidden);
        var day = db.AttendanceDays.Find(Day(m))!;
        var dispatch = db.Publications.Where(p => p.MovementId == id).OrderBy(p => p.Id)
            .Select(p => new DispatchView(p.Status, p.Attempts)).ToArray();
        return new(m.Id, m.Correlation, m.Run, m.Employee, m.Kind, m.Status, m.Created, m.Completed, m.Revision,
            m.Detections, m.Effects, m.Notices, m.Expected, m.DecisionKey, m.Scenario,
            new(day.Id, day.Counted, day.Recomputations), restricted ? m.Indicator : null, dispatch);
    }

    /// <summary>Confirms one owner effect and stores its original typed input and receipt together.</summary>
    /// <param name="db">Owner store.</param>
    /// <param name="id">Movement key.</param>
    /// <param name="input">Exact decision and original assignment route.</param>
    /// <param name="invocation">Verified SDK call.</param>
    /// <param name="faults">Local availability controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The original committed receipt or an explicit pre-commit refusal for this attempt.</returns>
    internal static async Task<Receipt> Decide(AttendanceDbContext db, Guid id, ApplyDecision input,
        RemoteInvocation invocation, Faults faults, CancellationToken ct)
    {
        var choice = input.Choice;
        var call = invocation.Call;
        if (choice.Key == Guid.Empty || choice.Operation == Guid.Empty || choice.Action is not ("Approved" or "Rejected")
            || choice.Action == "Rejected" && (string.IsNullOrWhiteSpace(choice.Reason) || choice.Reason.Length > 300)
            || choice.Action == "Approved" && choice.Reason != null || choice.Key.ToString("N") != call.IdempotencyKey
            || choice.Operation != call.OperationId || choice.Correlation.ToString("N") != call.Correlation)
            throw new RemoteFailure(RemoteError.Invalid);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var m = await db.Movements.SingleOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new RemoteFailure(RemoteError.Forbidden);
        var original = await db.Publications.Where(p => p.MovementId == id).OrderBy(p => p.Id)
            .Select(p => p.Payload).FirstOrDefaultAsync(ct);
        var manager = m.Manager is "manager" or "backup" && m.Manager != m.Subject;
        var authorized = choice.Actor switch
        {
            "admin" or "admin2" => input.Escalated ? m.Version == 2 && manager : m.Manager is null,
            "manager" or "backup" => !input.Escalated && manager && m.Manager == choice.Actor,
            _ => false
        };
        if (!authorized || m.Organization != "north" || m.Subject == choice.Actor || m.Correlation != choice.Correlation ||
            original == null || JsonSerializer.Deserialize<Referral>(original)!.Message.ToString("N") != call.Cause)
            throw new RemoteFailure(RemoteError.Forbidden);

        if (m.DecisionKey == choice.Key)
        {
            var prior = JsonSerializer.Deserialize<CommittedDecision>(m.DecisionBody!)!;
            if (prior.Input != input || prior.Invocation.Caller != invocation.Caller ||
                prior.Invocation.InputDigest != invocation.InputDigest ||
                prior.Invocation.Call with
                {
                    AttemptId = call.AttemptId
                } != call)
                throw new RemoteFailure(RemoteError.Conflict);
            return JsonSerializer.Deserialize<Receipt>(m.ReceiptJson!)!;
        }
        if (m.Status != "Pending" || choice.Revision != m.Revision ||
            await db.Movements.AnyAsync(x => x.DecisionKey == choice.Key, ct))
            throw new RemoteFailure(RemoteError.Conflict);

        if (faults.Unavailable || m.Scenario == "failure" || m.Scenario == "retry" && m.Faults == 0)
        {
            // Only this explicit result can authorize another attempt. A missing HTTP reply never can.
            m.Faults++;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(choice.Key, choice.Operation, choice.Correlation, id, "NoEffect", m.Revision, Now);
        }
        m.Status = choice.Action;
        m.DecisionKey = choice.Key;
        m.DecisionBody = JsonSerializer.Serialize(new CommittedDecision(input, invocation));
        m.Effects++;
        m.Notices++;
        m.Completed = Now;
        m.Revision++;
        var day = (await db.AttendanceDays.FindAsync([Day(m)], ct))!;
        day.Counted = m.Status == "Approved" ? 1 : 0;
        day.Recomputations++;
        var receipt = new Receipt(choice.Key, choice.Operation, choice.Correlation, id, m.Status, m.Revision, m.Completed.Value);
        m.ReceiptJson = JsonSerializer.Serialize(receipt);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (m.Scenario == "delay")
            await Task.Delay(6500, ct);
        if (m.Scenario == "lost-response")
            throw new RemoteFailure(RemoteError.Unavailable);
        return receipt;
    }
}
