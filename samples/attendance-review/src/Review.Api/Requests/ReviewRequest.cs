namespace Review.Api.Requests;

/// <summary>Holds one pinned presence workflow and its current decision reservation.</summary>
public sealed class ReviewRequest
{
    /// <summary>Stable request identity.</summary>
    public Guid Id
    {
        get; set;
    }
    /// <summary>Single instance across duplicate deliveries.</summary>
    public Guid Workflow { get; set; } = Guid.NewGuid();
    /// <summary>Owner trace.</summary>
    public Guid Correlation
    {
        get; set;
    }
    /// <summary>First delivery identifier.</summary>
    public Guid Message
    {
        get; set;
    }
    /// <summary>Simulation batch.</summary>
    public Guid Run
    {
        get; set;
    }
    /// <summary>Canonical first referral.</summary>
    public string Original { get; set; } = "";
    /// <summary>Synthetic case label.</summary>
    public string Employee { get; set; } = "";
    /// <summary>Identity barred from self-review.</summary>
    public string Subject { get; set; } = "";
    /// <summary>Fixed routing scope.</summary>
    public string Organization { get; set; } = "";
    /// <summary>Original manager.</summary>
    public string? Manager
    {
        get; set;
    }
    /// <summary>Movement direction.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Test case.</summary>
    public string Scenario { get; set; } = "";
    /// <summary>Reviewer policy.</summary>
    public string Mode { get; set; } = "";
    /// <summary>Owner timestamp.</summary>
    public long Created
    {
        get; set;
    }
    /// <summary>Time of admission.</summary>
    public long Received
    {
        get; set;
    }
    /// <summary>Pinned release number.</summary>
    public int Version
    {
        get; set;
    }
    /// <summary>Compiled release fingerprint.</summary>
    public string Digest { get; set; } = "";
    /// <summary>Latest accepted movement revision.</summary>
    public int OwnerRevision
    {
        get; set;
    }
    /// <summary>Optimistic concurrency token.</summary>
    public int Revision { get; set; } = 1;
    /// <summary>Business state.</summary>
    public string Status { get; set; } = "Submitted";
    /// <summary>Separate technical state.</summary>
    public string Operation { get; set; } = "Pending";
    /// <summary>Reserved action identifier.</summary>
    public Guid? OperationId
    {
        get; set;
    }
    /// <summary>Original owner idempotency key.</summary>
    public Guid? DecisionKey
    {
        get; set;
    }
    /// <summary>Private immutable decision for reconciliation.</summary>
    public string? Body
    {
        get; set;
    }
    /// <summary>Confirmed effect.</summary>
    public string? ReceiptJson
    {
        get; set;
    }
    /// <summary>Callback send count.</summary>
    public int Attempts
    {
        get; set;
    }
    /// <summary>Bounded reconciliation count.</summary>
    public int Checks
    {
        get; set;
    }
    /// <summary>Next eligible technical check.</summary>
    public long? RetryAt
    {
        get; set;
    }
    /// <summary>Next reminder deadline.</summary>
    public long? Reminder
    {
        get; set;
    }
    /// <summary>Time to transfer responsibility.</summary>
    public long? Deadline
    {
        get; set;
    }
    /// <summary>Last reminder number.</summary>
    public int Cycle
    {
        get; set;
    }
    /// <summary>Confirmed escalation.</summary>
    public bool Late
    {
        get; set;
    }
    /// <summary>Time for a simulated action.</summary>
    public long? AutoAt
    {
        get; set;
    }
    /// <summary>Confirmation timestamp.</summary>
    public long? Closed
    {
        get; set;
    }
}

/// <summary>Append-only history without indicators or human explanations.</summary>
public sealed class Change
{
    /// <summary>Chronological sequence.</summary>
    public long Id
    {
        get; set;
    }
    /// <summary>Related workflow.</summary>
    public Guid RequestId
    {
        get; set;
    }
    /// <summary>UTC event time.</summary>
    public long At { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    /// <summary>Signal or technical observation.</summary>
    public string Event { get; set; } = "";
    /// <summary>Observed business state.</summary>
    public string Status { get; set; } = "";
    /// <summary>Observed operation state.</summary>
    public string Operation { get; set; } = "";
    /// <summary>Causal identity.</summary>
    public Guid Cause
    {
        get; set;
    }
    /// <summary>Observed request revision.</summary>
    public int Revision
    {
        get; set;
    }
    /// <summary>Responsible reviewer.</summary>
    public string? Actor
    {
        get; set;
    }
}

/// <summary>Unique delivery ledger for transport identity and content checks.</summary>
public sealed class Delivery
{
    /// <summary>Producer message id.</summary>
    public Guid Id
    {
        get; set;
    }
    /// <summary>Related request.</summary>
    public Guid RequestId
    {
        get; set;
    }
    /// <summary>Canonical referral for replay comparison.</summary>
    public string Payload { get; set; } = "";
}

/// <summary>Simulated delivery for one recipient and one cycle.</summary>
public sealed class Notice
{
    /// <summary>Notification order.</summary>
    public long Id
    {
        get; set;
    }
    /// <summary>Request identity.</summary>
    public Guid RequestId
    {
        get; set;
    }
    /// <summary>Manager or admin group.</summary>
    public string Recipient { get; set; } = "";
    /// <summary>Zero for assignment and positive for reminders.</summary>
    public int Cycle
    {
        get; set;
    }
    /// <summary>Simulated delivery attempts.</summary>
    public int Attempts
    {
        get; set;
    }
    /// <summary>Scheduled time.</summary>
    public long Next
    {
        get; set;
    }
    /// <summary>Notification outcome.</summary>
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
