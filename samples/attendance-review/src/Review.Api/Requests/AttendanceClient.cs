using System.Text.Json;
using System.Text.Json.Nodes;
using AttendanceSample;
using Microsoft.EntityFrameworkCore;
using Review.Api.Infrastructure.Persistance.InboxDbContext;
using RequestProcessing.Core.RemoteCapability;

namespace Review.Api.Requests;

/// <summary>Approved command and the original routing decision made by the assigned workflow.</summary>
/// <param name="Choice">Immutable reviewer decision.</param>
/// <param name="Escalated">Confirmed transfer from the manager to administrators.</param>
internal sealed record ApplyDecision(Decision Choice, bool Escalated);

/// <summary>Safe movement projection for an authorized reviewer.</summary>
/// <param name="Id">Movement identity.</param>
/// <param name="Correlation">Original trace.</param>
/// <param name="Run">Simulation run.</param>
/// <param name="Employee">Synthetic employee label.</param>
/// <param name="Kind">Check-in or check-out.</param>
/// <param name="Status">Owner state.</param>
/// <param name="Created">Creation time in UTC milliseconds.</param>
/// <param name="Completed">Confirmation time in UTC milliseconds.</param>
/// <param name="Revision">Owner version.</param>
/// <param name="Detections">Detection attempts.</param>
/// <param name="Effects">Committed decisions.</param>
/// <param name="Notices">Employee notices.</param>
/// <param name="Expected">Scenario expectation.</param>
/// <param name="DecisionKey">Committed decision key.</param>
/// <param name="Scenario">Synthetic case.</param>
/// <param name="Day">Employee day totals.</param>
/// <param name="Indicator">Private indicator only for the authorized administrator.</param>
/// <param name="Dispatch">Owner referral progress.</param>
internal sealed record MovementView(Guid Id, Guid Correlation, Guid Run, string Employee, string Kind, string Status,
    long Created, long? Completed, int Revision, int Detections, int Effects, int Notices, string Expected,
    Guid? DecisionKey, string Scenario, DayView Day, string? Indicator, DispatchView[] Dispatch);

/// <summary>Attendance day affected by this movement.</summary>
/// <param name="Id">Employee day key.</param>
/// <param name="Counted">Provisional or final count.</param>
/// <param name="Recomputations">Final changes to this day.</param>
internal sealed record DayView(string Id, int Counted, int Recomputations);

/// <summary>Referral status without the original payload.</summary>
/// <param name="Status">Owner's send state.</param>
/// <param name="Attempts">Send count.</param>
internal sealed record DispatchView(string Status, int Attempts);

/// <summary>Pinned owner input and current attempt, stored before any remote call.</summary>
/// <param name="Pin">Original publisher selection.</param>
/// <param name="Input">Decision and original assignment route.</param>
/// <param name="Call">Stable owner key and trace with a distinct authorized attempt.</param>
internal sealed record DecisionReservation(RemotePin Pin, ApplyDecision Input, RemoteCall Call);

/// <summary>Calls only the enrolled Attendance server using the sample's protected publisher selections.</summary>
/// <param name="client">SDK client for the enrolled Workflow peer.</param>
/// <param name="demo">Per-run approval and trusted destinations.</param>
/// <param name="factory">Inbox-owned store used by the explicit replay check.</param>
public sealed partial class AttendanceClient(RemoteClient client, DemoTrust demo, IDbContextFactory<InboxDbContext> factory)
{
    private const string Operation = "presence.apply-decision";
    // Only successful, immutable reader selections survive a call. Both peers still check live grants on every delivery.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<RemotePin, object> approved = new();
    private sealed record Selection(Guid Id, bool Restricted);

    /// <summary>The same authenticated client is used to verify referral originals.</summary>
    internal RemoteClient Remote => client;

    /// <summary>Checks the selected application, service, version, schemas and digest against authenticated discovery.</summary>
    /// <typeparam name="TIn">Registered input shape.</typeparam>
    /// <typeparam name="TOut">Expected owner output.</typeparam>
    /// <param name="serviceId">Service recorded in the original binding.</param>
    /// <param name="operation">Previously approved operation.</param>
    /// <param name="ct">Current deadline.</param>
    /// <returns>Typed binding to the exact installed revision.</returns>
    internal async Task<RemoteBinding<TIn, TOut>> BindAsync<TIn, TOut>(string serviceId, string operation, CancellationToken ct)
    {
        var original = demo.Pin(serviceId, operation);
        if (!approved.TryGetValue(original, out var selection))
        {
            var manifest = await client.DiscoverAsync(DemoTrust.Application, ct);
            var binding = new RemoteBindings([original]).Approve<TIn, TOut>(demo.Trust, manifest, original, pin => pin == original);
            selection = approved.GetOrAdd(original, binding);
        }
        return selection as RemoteBinding<TIn, TOut> ?? throw new RemoteFailure(RemoteError.Conflict);
    }

    /// <summary>Retrieves owner evidence after Inbox visibility and role checks.</summary>
    /// <param name="id">Authorized movement ID.</param>
    /// <param name="restricted">Whether the Inbox verified the local administrator.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Board projection or no details if the owner is unavailable or refuses access.</returns>
    internal async Task<JsonNode?> ObserveAsync(Guid id, bool restricted, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1600));
        try
        {
            var binding = await BindAsync<Selection, MovementView>(DemoTrust.Movements, "movement.read", timeout.Token);
            var key = Guid.NewGuid();
            var subject = id.ToString("N");
            var call = new RemoteCall(subject, key.ToString("N"), key, Guid.NewGuid(), subject, subject);
            var view = await client.InvokeAsync(binding, new(id, restricted), call, timeout.Token);
            if (view.Id != id || !restricted && view.Indicator != null)
                return null;
            return JsonSerializer.SerializeToNode(view, JsonSerializerOptions.Web);
        }
        catch (Exception error) when (error is RemoteFailure or RemoteTrustException ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Captures the approved operation and referral identity inside the Inbox reservation.</summary>
    /// <param name="request">Original request and confirmed assignment.</param>
    /// <param name="decision">Reviewer choice with stable owner key.</param>
    /// <returns>Complete command to persist before dispatch.</returns>
    internal DecisionReservation Prepare(ReviewRequest request, Decision decision) =>
        new(demo.Pin(DemoTrust.Movements, Operation), new(decision, request.Late), new(request.Id.ToString("N"), decision.Key.ToString("N"),
            decision.Operation, Guid.NewGuid(), request.Message.ToString("N"), request.Correlation.ToString("N")));

    /// <summary>Uses the original binding to invoke one authorized attempt or read its receipt independently.</summary>
    /// <param name="reservation">Persisted owner input and attempt.</param>
    /// <param name="send">True only for a separately reserved invocation.</param>
    /// <param name="ct">Current deadline.</param>
    /// <returns>Verified owner reply, including an explicit no-effect refusal on invocation.</returns>
    internal async Task<Receipt> ContactAsync(DecisionReservation reservation, bool send, CancellationToken ct)
    {
        var binding = await BindAsync<ApplyDecision, Receipt>(DemoTrust.Movements, Operation, ct);
        if (binding.Pin != reservation.Pin)
            throw new RemoteFailure(RemoteError.Conflict);
        // TODO-SDK-09 Use the saved input and key for the independent receipt lookup.
        return send
            ? await client.InvokeAsync(binding, reservation.Input, reservation.Call, ct)
            : await client.ReadReceiptAsync(binding, reservation.Input, reservation.Call, ct);
    }

    /// <summary>Exercises same-key replay and contradiction against an already confirmed synthetic decision.</summary>
    /// <param name="id">Closed Inbox request.</param>
    /// <param name="ct">Probe deadline.</param>
    /// <returns>Completion after both receipt paths agree and the owner still has one effect.</returns>
    internal async Task ProveAsync(Guid id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var request = await db.ReviewRequests.AsNoTracking().SingleAsync(r => r.Id == id && r.Closed != null, ct);
        var original = JsonSerializer.Deserialize<DecisionReservation>(request.Body!)!;
        var receipt = JsonSerializer.Deserialize<Receipt>(request.ReceiptJson!)!;
        if (receipt.Id != id || receipt.Key != request.DecisionKey || receipt.Operation != request.OperationId ||
            receipt != await ContactAsync(original, false, ct) || receipt != await ContactAsync(original, true, ct))
            throw new InvalidDataException("Receipt replay differs from the confirmed decision.");

        var choice = original.Input.Choice;
        var opposite = choice.Action == "Approved"
            ? choice with
            {
                Action = "Rejected",
                Reason = "Contradiction check"
            }
            : choice with
            {
                Action = "Approved",
                Reason = null
            };
        var changed = original with
        {
            Input = original.Input with
            {
                Choice = opposite
            }
        };
        var foreign = original with
        {
            Pin = original.Pin with
            {
                Caller = original.Pin.Caller with
                {
                    ServiceId = DemoTrust.Referrals
                }
            }
        };
        foreach (var invalid in new[] { changed, foreign })
            foreach (var send in new[] { true, false })
            {
                try
                {
                    await ContactAsync(invalid, send, ct);
                    throw new InvalidDataException("A conflicting decision was accepted.");
                }
                catch (RemoteFailure error) when (error.Error == RemoteError.Conflict) { }
            }
        var current = await ObserveAsync(id, false, ct);
        if (current?["effects"]?.GetValue<int>() != 1 || current["notices"]?.GetValue<int>() != 1 ||
            current["day"]?["recomputations"]?.GetValue<int>() != 1 || receipt != await ContactAsync(original, false, ct))
            throw new InvalidDataException("Owner evidence changed after replay.");
        Console.WriteLine("PASS SDK decision replay, receipt, input and service conflicts and single owner effect");
    }
}
