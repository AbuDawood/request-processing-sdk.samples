using System.Text.Json;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;
using Attendance.Api.Simulation;
using Microsoft.EntityFrameworkCore;
using RequestProcessing.Core.RemoteCapability;

namespace Attendance.Api.Movements;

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

/// <summary>Original command evidence stored with the owner effect.</summary>
/// <param name="Input">Exact application input.</param>
/// <param name="Invocation">Verified caller, key, digest and original call.</param>
internal sealed record CommittedDecision(ApplyDecision Input, RemoteInvocation Invocation);

/// <summary>Exposes only the selected movement, its decision and its independent receipt lookup.</summary>
internal static class MovementOperations
{
    private sealed record Selection(Guid Id, bool Restricted);

    /// <summary>Registers the explicitly approved owner contracts.</summary>
    /// <param name="service">Attendance movement service on the private server.</param>
    internal static void Declare(RemoteService service)
    {
        // TODO-SDK-05 Pair the command with a receipt reader for interrupted calls.
        service.Query<Selection, MovementView, Reader>("movement.read", 1, RestOperation.Selected);
        service.Command<ApplyDecision, Receipt, Writer, ReceiptReader>("presence.apply-decision", 1, RestOperation.Execute);
    }

    private static Guid Subject(RemoteCall call) =>
        Guid.TryParseExact(call.Subject, "N", out var id) && id != Guid.Empty && id.ToString("N") == call.Subject
            ? id : throw new RemoteFailure(RemoteError.Forbidden);

    private sealed class Reader(AttendanceDbContext db) : IRemoteHandler<Selection, MovementView>
    {
        /// <inheritdoc />
        public Task<MovementView> HandleAsync(Selection input, RemoteInvocation call, CancellationToken cancellationToken)
        {
            if (Subject(call.Call) != input.Id)
                throw new RemoteFailure(RemoteError.Forbidden);
            return Task.FromResult(MovementService.Observe(db, input.Id, input.Restricted));
        }
    }

    private sealed class Writer(AttendanceDbContext db, Faults faults) : IRemoteHandler<ApplyDecision, Receipt>
    {
        /// <inheritdoc />
        public Task<Receipt> HandleAsync(ApplyDecision input, RemoteInvocation call, CancellationToken cancellationToken) =>
            MovementService.Decide(db, Subject(call.Call), input, call, faults, cancellationToken);
    }

    private sealed class ReceiptReader(AttendanceDbContext db, Faults faults) : IRemoteReceiptReader<Receipt>
    {
        /// <inheritdoc />
        public async Task<ReceiptLookup<Receipt>?> ReadAsync(ReceiptRequest request, CancellationToken cancellationToken)
        {
            if (faults.Unavailable)
                throw new RemoteFailure(RemoteError.Unavailable);
            var id = Subject(request.Call);
            var movement = await db.Movements.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
            if (movement?.DecisionKey is null)
                return null;
            var original = JsonSerializer.Deserialize<CommittedDecision>(movement.DecisionBody!)!.Invocation;
            if (original.Caller != request.Caller || original.InputDigest != request.InputDigest ||
                original.Call with
                {
                    AttemptId = request.Call.AttemptId
                } != request.Call)
                throw new RemoteFailure(RemoteError.Conflict);
            return new(original.IdempotencyKey, original.InputDigest, JsonSerializer.Deserialize<Receipt>(movement.ReceiptJson!)!);
        }
    }
}
