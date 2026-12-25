using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Review.Api.Diagnostics;
using Review.Api.Infrastructure.Persistance.InboxDbContext;
using RequestProcessing.Core.RemoteCapability;
using RequestProcessing.Core.Workflow.Decisions;
using static Review.Api.Requests.ReferralHandler;
using static Review.Api.Requests.ReviewClock;

namespace Review.Api.Requests;

/// <summary>A human choice against one displayed revision.</summary>
/// <param name="Revision">Version shown on the board.</param>
/// <param name="Signal">Approve or reject signal.</param>
/// <param name="Reason">Private rejection explanation.</param>
public sealed record Choice(
    int Revision,
    string Signal,
    string? Reason);

/// <summary>Reserves a reviewer action before REST and confirms only an exact owner receipt.</summary>
/// <param name="factory">Creates a fresh context on either side of a network call.</param>
/// <param name="attendance">Pinned Attendance SDK client.</param>
/// <param name="rules">Pinned DLL evaluator.</param>
internal sealed class ReviewService(IDbContextFactory<InboxDbContext> factory, AttendanceClient attendance, WorkflowRules rules)
{
    // The owner has a single SQLite writer. Allow a busy transaction to finish before reconciling.
    private static readonly TimeSpan DecisionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Checks the actor, version and signal in one SQLite reservation.</summary>
    /// <param name="id">Request identity.</param>
    /// <param name="actor">Trusted demo header value.</param>
    /// <param name="choice">Human action.</param>
    /// <returns>A refusal or the reserved decision key.</returns>
    internal async Task<IResult> Act(Guid id, string actor, Choice choice)
    {
        Decision decision;
        DecisionReservation reservation;
        int revision;
        await using (var db = factory.CreateDbContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var r = db.ReviewRequests.Find(id);
            if (r is null || !Reviewers.Assigned(r, actor))
                return Results.StatusCode(403);
            if (choice.Revision != r.Revision || r.Operation != "Pending")
                return Results.Conflict();
            if (choice.Signal == "reject" && (string.IsNullOrWhiteSpace(choice.Reason) || choice.Reason.Length > 300))
                return Results.BadRequest("Give a reason of up to 300 characters.");
            var evaluation = rules.Evaluate(r, choice.Signal);
            if (evaluation.Disposition != DecisionDisposition.Applied || evaluation.IsTerminal != true)
            {
                Record(db, r, $"Refused {evaluation.Reason}", r.Workflow, actor);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.BadRequest(evaluation.Reason);
            }
            decision = new Decision(Guid.NewGuid(), Guid.NewGuid(), r.Correlation, r.OwnerRevision, evaluation.State!,
                actor, choice.Signal == "reject" ? choice.Reason?.Trim() : null);
            r.OperationId = decision.Operation;
            r.DecisionKey = decision.Key;
            reservation = attendance.Prepare(r, decision);
            r.AutoAt = null;
            // TODO-SDK-08 Persist the decision and attempt before calling the owner.
            Reserve(db, r, reservation, choice.Signal);
            revision = r.Revision;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Contact(id, reservation, true, revision);
        return Results.Ok(new
        {
            decision.Key,
            decision.Operation
        });
    }

    private static void Reserve(InboxDbContext db, ReviewRequest r, DecisionReservation attempt, string signal)
    {
        var decision = attempt.Input.Choice;
        r.Body = JsonSerializer.Serialize(attempt);
        r.Operation = "InProgress";
        r.Revision++;
        r.Attempts++;
        r.RetryAt = Now + (long)DecisionTimeout.TotalMilliseconds + 5000;
        Record(db, r, signal, decision.Operation, decision.Actor);
        Record(db, r, "Attempt reserved", attempt.Call.AttemptId);
    }

    /// <summary>Reads the receipt first. Only a definitive refusal allows an automatic resend.</summary>
    /// <param name="id">Reserved request.</param>
    /// <param name="actor">Manual recovery actor, or null for a due technical check.</param>
    /// <returns>Recovery outcome without generating a fresh decision.</returns>
    internal async Task<IResult> Recover(Guid id, string? actor = null)
    {
        await using var db = factory.CreateDbContext();
        var r = db.ReviewRequests.Find(id);
        if (r?.Body is null || r.Closed.HasValue)
            return Results.Conflict();
        if (actor is not null && !Reviewers.Assigned(r, actor))
            return Results.StatusCode(403);
        if (actor is null ? !(r.RetryAt <= Now) : r.Operation != "Failed")
            return Results.Conflict();
        var reservation = JsonSerializer.Deserialize<DecisionReservation>(r.Body)!;
        return await Contact(id, reservation, false, r.Revision, actor);
    }

    private const string NoEffect = "No effect confirmed";

    private async Task<IResult> Contact(Guid id, DecisionReservation attempt, bool send, int revision, string? actor = null)
    {
        var decision = attempt.Input.Choice;
        var started = Stopwatch.GetTimestamp();
        Receipt? receipt = null;
        RemoteError? failure = null;
        try
        {
            using var timeout = new CancellationTokenSource(DecisionTimeout);
            receipt = await attendance.ContactAsync(attempt, send, timeout.Token);
        }
        catch (RemoteFailure error)
        {
            failure = error.Error;
        }
        catch (RemoteTrustException)
        {
            failure = RemoteError.Forbidden;
        }
        catch (OperationCanceledException)
        {
            failure = RemoteError.Unavailable;
        }
        Measurements.Add(send ? "REST decision" : "REST receipt", Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        await using var db = factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        var r = db.ReviewRequests.Single(x => x.Id == id);
        if (r.DecisionKey != decision.Key || r.OperationId != decision.Operation || r.Closed.HasValue ||
            r.Correlation != decision.Correlation || r.Revision != revision || r.OwnerRevision != decision.Revision)
            return Results.Conflict();
        var resend = false;
        var matches = receipt is not null && receipt.Id == id && receipt.Key == decision.Key &&
            receipt.Operation == decision.Operation && receipt.Correlation == r.Correlation;
        if (matches && receipt!.Outcome == decision.Action && receipt.Revision == decision.Revision + 1)
        {
            r.Status = receipt.Outcome;
            r.Operation = "Succeeded";
            r.ReceiptJson = JsonSerializer.Serialize(receipt);
            r.Closed = Now;
            r.Reminder = r.Deadline = r.RetryAt = null;
            r.Revision++;
            Record(db, r, send ? "Confirmed" : "Receipt recovered", decision.Key, decision.Actor);
            Measurements.Add("End to end", r.Closed.Value - r.Created);
        }
        else if (!send && failure == RemoteError.Pending && (actor is not null || r.Attempts < 4) &&
            db.History.Any(h => h.RequestId == id && h.Event == NoEffect && h.Cause == attempt.Call.AttemptId))
        {
            // Neither a missing receipt nor a human retry authorizes a write on its own.
            resend = true;
            if (actor is not null)
                r.Checks = 0;
            attempt = attempt with
            {
                Call = attempt.Call with
                {
                    AttemptId = Guid.NewGuid()
                }
            };
            Reserve(db, r, attempt, "Repeat original key");
        }
        else
        {
            r.Revision++;
            var refused = send && matches && receipt!.Outcome == "NoEffect" && receipt.Revision == decision.Revision;
            var exhausted = failure is RemoteError.Conflict or RemoteError.Forbidden or RemoteError.Invalid or RemoteError.Unauthorized ||
                receipt is not null && !refused || refused && r.Attempts >= 4 || r.Checks >= 3;
            r.Operation = exhausted ? "Failed" : refused ? "WaitingRetry" : "Unconfirmed";
            r.RetryAt = exhausted ? null : Now + (r.Checks++ switch
            {
                0 => 5000,
                1 => 15000,
                _ => 30000
            });
            Record(db, r, refused ? NoEffect : failure?.ToString() ?? "Receipt mismatch", attempt.Call.AttemptId);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (resend)
            return await Contact(id, attempt, true, r.Revision);
        return Results.Ok(new
        {
            r.Operation,
            r.Attempts
        });
    }
}
