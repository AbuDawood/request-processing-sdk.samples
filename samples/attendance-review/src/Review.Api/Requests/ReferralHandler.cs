using System.Diagnostics;
using System.Text.Json;
using AttendanceSample;
using Microsoft.EntityFrameworkCore;
using RequestProcessing.Core.RemoteCapability;
using Review.Api.Diagnostics;
using Review.Api.Infrastructure.Persistance.InboxDbContext;

namespace Review.Api.Requests;

/// <summary>Authenticated publication history for one movement, independent of delivery order.</summary>
/// <param name="First">Original referral that determines the reviewer and causal message.</param>
/// <param name="Copy">Exact retained snapshot for the requested logical message.</param>
/// <param name="CurrentRevision">Latest committed movement revision offered for review.</param>
internal sealed record ReferralEvidence(Referral First, Referral Copy, int CurrentRevision);

/// <summary>Local review clock and temporary intake controls.</summary>
/// <param name="configuration">Optional shorter timings for automated exercises.</param>
public sealed class ReviewClock(IConfiguration configuration)
{
    /// <summary>Pause the durable consumer without stopping board queries.</summary>
    public volatile bool Paused;
    /// <summary>Interval between reminder cycles in milliseconds.</summary>
    public int Interval { get; } = Math.Clamp(configuration.GetValue("reminder", 30), 1, 3600) * 1000;
    /// <summary>Delay before moving an unanswered task to administrators.</summary>
    public int Deadline { get; } = Math.Clamp(configuration.GetValue("deadline", 120), 2, 86400) * 1000;
    /// <summary>UTC time used by persistent deadlines.</summary>
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed partial class AttendanceClient
{
    /// <summary>Loads the original through Attendance's pinned, independently authorized read operation.</summary>
    /// <param name="message">Transport claims used only to locate the authoritative snapshot.</param>
    /// <param name="token">Bounds the remote read without holding an Inbox writer lock.</param>
    /// <returns>Owner evidence for the original assignment, exact delivery and current movement.</returns>
    internal async Task<ReferralEvidence> OriginalAsync(Referral message, CancellationToken token)
    {
        var movement = message.Id.ToString("N");
        var call = new RemoteCall(movement, message.Message.ToString("N"), message.Message, Guid.NewGuid(),
            movement, message.Correlation.ToString("N"));
        var binding = await BindAsync<Guid, ReferralEvidence>(DemoTrust.Referrals, "presence.original", token);
        return await Remote.InvokeAsync(binding, message.Message, call, token);
    }
}

/// <summary>Admits Wolverine deliveries exactly once per business identity.</summary>
public static class ReferralHandler
{
    /// <summary>Atomically records transport identity, workflow pin, assignment and first notice.</summary>
    /// <param name="message">Producer referral snapshot.</param>
    /// <param name="factory">Local database factory.</param>
    /// <param name="clock">Run timings and intake pause.</param>
    /// <param name="rules">Compiled frozen plans.</param>
    /// <param name="demo">Pinned application registration and active publishing grant.</param>
    /// <param name="owner">Authenticated Attendance client for original reads.</param>
    /// <param name="token">Shuts down the paused listener safely.</param>
    /// <returns>Completion after the local receipt commits.</returns>
    public static async Task Handle(Referral message, IDbContextFactory<InboxDbContext> factory,
        ReviewClock clock, WorkflowRules rules, DemoTrust demo, AttendanceClient owner, CancellationToken token)
    {
        while (clock.Paused)
            await Task.Delay(100, token);
        var received = ReviewClock.Now;
        if (message.Source != DemoTrust.Application || message.Version is not (1 or 2) || message.Id == Guid.Empty ||
            message.Correlation == Guid.Empty || message.Message == Guid.Empty || message.Revision < 1 ||
            message.Organization is not ("north" or "south") || string.IsNullOrWhiteSpace(message.Subject))
            throw new InvalidDataException("Invalid referral identity");

        // The isolated queue identifies a possible delivery. Only the enrolled owner can attest to its contents.
        ReferralEvidence evidence;
        for (var retry = 0; ; retry++)
        {
            demo.Trust.CheckPeer(DemoTrust.Server, demo.Publish);
            var lookup = Stopwatch.GetTimestamp();
            try
            {
                evidence = await owner.OriginalAsync(message, token);
                Measurements.Add("Original HTTPS", Stopwatch.GetElapsedTime(lookup).TotalMilliseconds);
                break;
            }
            catch (RemoteFailure failure) when (retry < 3 && failure.Error is RemoteError.Unavailable or RemoteError.Pending)
            {
                await Task.Delay(TimeSpan.FromSeconds(retry switch
                {
                    0 => 5,
                    1 => 15,
                    _ => 30
                }), token);
            }
        }

        if (evidence.First.Id != message.Id || evidence.First.Revision != 1 ||
            evidence.First.Message == Guid.Empty || evidence.Copy.Message != message.Message ||
            evidence.CurrentRevision < evidence.Copy.Revision || evidence.Copy.Revision < 1 ||
            evidence.Copy with
            {
                Message = evidence.First.Message,
                Revision = 1,
                Manager = evidence.First.Manager
            } != evidence.First)
            throw new InvalidDataException("The owner returned incompatible referral evidence.");

        await using var db = factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        demo.Trust.CheckPeer(DemoTrust.Server, demo.Publish);
        var r = db.ReviewRequests.Find(message.Id);
        var payload = JsonSerializer.Serialize(message);
        var seen = db.Deliveries.Find(message.Message);
        if (message == evidence.Copy && seen is null)
            db.Deliveries.Add(new Delivery { Id = message.Message, RequestId = message.Id, Payload = payload });
        if (message != evidence.Copy)
        {
            if (r is null)
                throw new InvalidDataException("Changed referral cannot start a review.");
            Record(db, r, "Conflict", message.Message);
        }
        else if (seen is not null)
        {
            if (r is null || seen.RequestId != r.Id)
                throw new InvalidDataException("Missing or conflicting delivery destination.");
            Record(db, r, payload == seen.Payload ? "Duplicate" : "Conflict", message.Message);
        }
        else if (r is not null)
        {
            var outcome = "Conflict";
            if (JsonSerializer.Deserialize<Referral>(r.Original) == evidence.First && r.Message == evidence.First.Message)
            {
                if (message.Revision < r.OwnerRevision)
                    outcome = "Obsolete";
                else if (message.Revision == r.OwnerRevision)
                    outcome = "Duplicate";
                else if (r.Operation == "Pending")
                {
                    r.OwnerRevision = evidence.CurrentRevision;
                    r.Revision++;
                    outcome = "Updated, original reviewer retained";
                }
            }
            Record(db, r, outcome, message.Message);
        }
        else
        {
            var first = evidence.First;
            var now = ReviewClock.Now;
            r = new ReviewRequest
            {
                Id = first.Id,
                Message = first.Message,
                Correlation = first.Correlation,
                Run = first.Run,
                Original = JsonSerializer.Serialize(first),
                Employee = first.Employee,
                Subject = first.Subject,
                Manager = first.Manager,
                Organization = first.Organization,
                Kind = first.Kind,
                Scenario = first.Scenario,
                Mode = first.Mode,
                Created = first.Created,
                Received = now,
                Version = first.Version,
                Digest = rules.Digest(first.Version),
                OwnerRevision = evidence.CurrentRevision
            };
            db.Add(r);
            Record(db, r, "Submitted", r.Message);
            if (r.OwnerRevision > 1)
                Record(db, r, "Updated, original reviewer retained", r.Message);
            var manager = r.Manager;
            if (manager is null || (Reviewers.People.TryGetValue(manager, out var actor) &&
                actor == ("Manager", r.Organization) && manager != r.Subject))
            {
                var signal = manager is null ? "admin" : "manager";
                r.Status = rules.Evaluate(r, signal).State!;
                Record(db, r, signal, r.Workflow);
                Notify(db, r, manager ?? "admins", 0);
                if (r.Version == 2 && manager is not null)
                {
                    r.Reminder = now + clock.Interval;
                    r.Deadline = now + clock.Deadline;
                }
                if (r.Mode == "automatic")
                    r.AutoAt = now + first.Delay + (r.Version == 1 ? 0 : r.Scenario switch
                    {
                        "escalation" => clock.Deadline + 500,
                        "reminders" => clock.Interval * 2 + 500,
                        _ => 0
                    });
            }
            else
                Record(db, r, "Restricted routing", r.Message);
            Measurements.Add("Queue and dispatch", received - r.Created);
        }
        var started = Stopwatch.GetTimestamp();
        await db.SaveChangesAsync(token);
        demo.Trust.CheckPeer(DemoTrust.Server, demo.Publish);
        await tx.CommitAsync(token);
        Measurements.Add("SQLite commit", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>Captures a non-sensitive chronological history entry.</summary>
    /// <param name="db">Pending transaction.</param>
    /// <param name="r">Current request.</param>
    /// <param name="name">Signal or observation.</param>
    /// <param name="cause">Causal identifier.</param>
    /// <param name="actor">Optional reviewer.</param>
    internal static void Record(InboxDbContext db, ReviewRequest r, string name, Guid cause, string? actor = null) =>
        db.History.Add(new Change
        {
            RequestId = r.Id,
            Event = name,
            Cause = cause,
            Status = r.Status,
            Operation = r.Operation,
            Revision = r.Revision,
            Actor = actor
        });

    /// <summary>Enqueues a unique simulated notice in the current transaction.</summary>
    /// <param name="db">Local store.</param>
    /// <param name="r">Request being assigned or reminded.</param>
    /// <param name="recipient">User or role.</param>
    /// <param name="cycle">Monotonic cycle within the visit.</param>
    internal static void Notify(InboxDbContext db, ReviewRequest r, string recipient, int cycle) =>
        db.Notices.Add(new Notice { RequestId = r.Id, Recipient = recipient, Cycle = cycle, Next = ReviewClock.Now });
}
