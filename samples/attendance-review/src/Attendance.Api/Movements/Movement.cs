namespace Attendance.Api.Movements;

/// <summary>Owns detection, the final movement effect and its original receipt.</summary>
public sealed class Movement
{
    /// <summary>Monotonic identifier for readable case names.</summary>
    public long Sequence
    {
        get; set;
    }
    /// <summary>Immutable movement key.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Trace across both hosts.</summary>
    public Guid Correlation { get; set; } = Guid.NewGuid();
    /// <summary>Simulation batch.</summary>
    public Guid Run
    {
        get; set;
    }
    /// <summary>Unique employee label.</summary>
    public string Employee { get; set; } = "";
    /// <summary>Actor identity for self-review checks.</summary>
    public string Subject { get; set; } = "";
    /// <summary>Employee office.</summary>
    public string Organization { get; set; } = "north";
    /// <summary>Manager snapshot at creation.</summary>
    public string? Manager
    {
        get; set;
    }
    /// <summary>CheckIn or CheckOut.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Seeded simulation choice.</summary>
    public string Scenario { get; set; } = "";
    /// <summary>Independent expected movement outcome.</summary>
    public string Expected { get; set; } = "";
    /// <summary>Selected reviewer mode.</summary>
    public string Mode { get; set; } = "";
    /// <summary>Requested workflow release.</summary>
    public int Version
    {
        get; set;
    }
    /// <summary>Reviewer delay in milliseconds.</summary>
    public int Delay
    {
        get; set;
    }
    /// <summary>Creation instant in UTC milliseconds.</summary>
    public long Created
    {
        get; set;
    }
    /// <summary>Current detection or movement outcome.</summary>
    public string Status { get; set; } = "";
    /// <summary>Restricted local evidence.</summary>
    public string? Indicator
    {
        get; set;
    }
    /// <summary>Movement concurrency version.</summary>
    public int Revision { get; set; } = 1;
    /// <summary>Detection attempts including retries.</summary>
    public int Detections { get; set; } = 1;
    /// <summary>Next detection retry.</summary>
    public long? DetectAt
    {
        get; set;
    }
    /// <summary>Count of confirmed mutations.</summary>
    public int Effects
    {
        get; set;
    }
    /// <summary>Number of local employee notifications.</summary>
    public int Notices
    {
        get; set;
    }
    /// <summary>Original private callback body.</summary>
    public string? DecisionBody
    {
        get; set;
    }
    /// <summary>Globally unique decision key.</summary>
    public Guid? DecisionKey
    {
        get; set;
    }
    /// <summary>Original callback response.</summary>
    public string? ReceiptJson
    {
        get; set;
    }
    /// <summary>Final outcome timestamp.</summary>
    public long? Completed
    {
        get; set;
    }
    /// <summary>Consumed simulation faults.</summary>
    public int Faults
    {
        get; set;
    }
}

/// <summary>Projects the counted movements for one employee and UTC date.</summary>
public sealed class AttendanceDay
{
    /// <summary>Employee and UTC day.</summary>
    public string Id { get; set; } = "";
    /// <summary>Provisional and approved movements.</summary>
    public int Counted
    {
        get; set;
    }
    /// <summary>Final changes applied to this total.</summary>
    public int Recomputations
    {
        get; set;
    }
}

/// <summary>Durable intent delivered through the Wolverine queue after the owner transaction.</summary>
public sealed class Publication
{
    /// <summary>Outbox order.</summary>
    public long Id
    {
        get; set;
    }
    /// <summary>Parent movement.</summary>
    public Guid MovementId
    {
        get; set;
    }
    /// <summary>Immutable referral.</summary>
    public string Payload { get; set; } = "";
    /// <summary>Next eligible dispatch in UTC milliseconds.</summary>
    public long Next
    {
        get; set;
    }
    /// <summary>Number of sends attempted.</summary>
    public int Attempts
    {
        get; set;
    }
    /// <summary>Dispatch or retry state.</summary>
    public string Status { get; set; } = "Pending";
}

/// <summary>Carries only routing, tracing and synthetic test facts between independent hosts.</summary>
/// <param name="Source">Producer contract.</param>
/// <param name="Id">Stable movement and request identity.</param>
/// <param name="Message">Publication identifier.</param>
/// <param name="Correlation">End-to-end trace.</param>
/// <param name="Run">Generator batch.</param>
/// <param name="Employee">Synthetic label.</param>
/// <param name="Subject">Identity excluded from reviewing their own request.</param>
/// <param name="Organization">Fixed office scope.</param>
/// <param name="Manager">Original manager or confirmed absence.</param>
/// <param name="Kind">Direction of movement.</param>
/// <param name="Revision">Movement version used by the callback.</param>
/// <param name="Scenario">Simulation case.</param>
/// <param name="Mode">Reviewer policy for this case.</param>
/// <param name="Version">Workflow selected at creation.</param>
/// <param name="Created">Movement time in UTC milliseconds.</param>
/// <param name="Delay">Reviewer wait in milliseconds.</param>
[Wolverine.Attributes.MessageIdentity("attendance.presence.v1")]
public sealed record Referral(
    string Source,
    Guid Id,
    Guid Message,
    Guid Correlation,
    Guid Run,
    string Employee,
    string Subject,
    string Organization,
    string? Manager,
    string Kind,
    int Revision,
    string Scenario,
    string Mode,
    int Version,
    long Created,
    int Delay);

/// <summary>Binds a human choice to its immutable operation and movement version.</summary>
/// <param name="Key">Idempotency key.</param>
/// <param name="Operation">Reserved operation.</param>
/// <param name="Correlation">Original trace.</param>
/// <param name="Revision">Expected owner revision.</param>
/// <param name="Action">Approved or Rejected.</param>
/// <param name="Actor">Reviewer identifier.</param>
/// <param name="Reason">Private explanation for rejection.</param>
public sealed record Decision(
    Guid Key,
    Guid Operation,
    Guid Correlation,
    int Revision,
    string Action,
    string Actor,
    string? Reason);

/// <summary>Returns the original committed effect on retries.</summary>
/// <param name="Key">Decision identifier.</param>
/// <param name="Operation">Operation identifier.</param>
/// <param name="Correlation">Original trace.</param>
/// <param name="Id">Movement affected.</param>
/// <param name="Outcome">Committed result.</param>
/// <param name="Revision">Resulting movement version.</param>
/// <param name="At">Commit time in UTC milliseconds.</param>
public sealed record Receipt(
    Guid Key,
    Guid Operation,
    Guid Correlation,
    Guid Id,
    string Outcome,
    int Revision,
    long At);
