# How an Attendance decision works

A manager chooses **Approve**. Attendance records the decision, but the network drops the reply. The board still says **Unconfirmed**. Should the manager approve again?

**No.** Review saved the original command before sending it. Attendance saved a receipt alongside the effect. Review can ask for that receipt and finish the same decision. This guide explains how the two hosts make that possible, using the sample's actual states, storage and HTTP calls.

[Run the board](README.md#start-the-board) · [Follow the successful case](#follow-one-check-in) · [Diagnose a lost reply](#what-if-the-reply-disappears) · [Adapt the design](#use-the-pattern-in-your-application)

## What runs where?

```mermaid
flowchart TB
    B[Browser] -->|Review actions and queries| R[Review.Api]
    R -->|Simulation controls| A[Attendance.Api]
    A -->|Movement, publication and receipt| D[(attendance.db)]
    A -->|Publish after commit| Q[(messages.db)]
    Q -->|Wolverine presence queue| R
    R -->|Assignment, attempt and history| I[(inbox.db)]
    R -->|Original, details, decision and receipt over HTTPS| A
```

There are **two application databases and one transport database** in `.local/runs/<name>/`. Each application writes its own business data. The shared transport carries messages. Neither host needs to join a table in the other application's database.

| Responsibility | What the sample chooses | What the SDK contributes |
| --- | --- | --- |
| Decide the next workflow state | Review selects a definition, checks the demo actor against a local roster and saves the outcome. | Workflow compiles the YAML and evaluates one signal against one state. |
| Publish work for review | Attendance stores a publication with the movement. A background worker sends it via Wolverine and SQLite. | RemoteCapability resolves the declared publisher and calls the registered sender with the owner's transaction. |
| Ask the owner to act | Review stores the intended action and calls Attendance. Attendance enforces its rules, updates the day and saves the receipt. | RemoteCapability discovers versioned operations, checks the binding and carries the typed request or receipt lookup. |

The sample owns the reviewer loop, deadlines, retry policy and storage. You can run it without the SQL Server adapters or a hosted workflow engine. The synthetic reviewer selector is a demonstration control. Replace it with authenticated identities and server-side authorization in an application.

## How do the hosts find each other?

The default pair uses four loopback listeners. You only open the board in a browser.

| Listener | Purpose |
| --- | --- |
| HTTP 5181 on Review | Board and reviewer API |
| HTTP 5180 on Attendance | Local simulator controls forwarded by Review |
| HTTPS 5182 on Attendance | Peer enrollment, discovery and business operations |
| HTTPS 5183 on Review | Peer enrollment and callbacks |

The browser never needs a peer credential.

Setup prepares separate host identities, protected trust records and local certificates. The peers enroll and approve the catalogue. Review compares authenticated discovery with its stored selection before using a typed operation. A changed selection fails the binding check. This prevents a pending decision from silently moving to a different contract.

The server `timekeeping` exposes the miniapp `attendance`. Its two services have distinct, required IDs. The following excerpt from the host declaration maps each ID to the method that registers its operations.

```csharp
application.AddService(DemoTrust.Referrals, ReferralSender.Declare);
application.AddService(DemoTrust.Movements, MovementOperations.Declare);
```

| Service | Operation, version 1 | Direction and purpose |
| --- | --- | --- |
| `referrals` | `presence.referred` | Attendance publishes a message to Review when a movement needs attention. |
| `referrals` | `presence.original` | Review asks Attendance for the first referral, the delivered copy and the current owner revision. |
| `movements` | `movement.read` | Review requests an authorized projection for the board. |
| `movements` | `presence.apply-decision` | Review invokes a command or separately reads its receipt. The two calls have distinct grants. |

**Where would a gateway fit?** The running pair calls the owner directly. Consider the same operation behind a gateway that replaces the public prefix with an internal prefix.

```text
Direct in this sample
https://127.0.0.1:5182/remote/v1/attendance/movements/presence.apply-decision/1/invoke

Example caller URL through a gateway
https://gateway.example/time/remote/v1/attendance/movements/presence.apply-decision/1/invoke

Example URL received by the owner after forwarding
https://owner.example/internal/remote/v1/attendance/movements/presence.apply-decision/1/invoke
```

In that deployment both peers use the same advertised gateway address for the owner. Configure the owner's `RemoteTrust` with the actual HTTPS origin and path prefix it receives as `inbound`. Preserve the operation suffix, request method, payload and required headers when forwarding. Route the companion `/receipt` call and enrollment callbacks too. Changing a URL does not change the service ID. The local sample only listens on loopback.

## Follow one check-in

Choose **Standard**, **manual**, **no-manager** and a batch of one. Watch the same item in **Inbox**, **History** and **Trace**.

### 1. Commit the check-in and the obligation to send

Attendance creates a pending movement, provisionally counts it for the day and stages a serialized referral in its own database. The sender checks that it received the active transaction and connection. A rollback discards the publication with the movement. This prevents a reviewer from receiving a check-in that was never saved.

After commit, a worker reads eligible publications and sends them to the `presence` queue. Sending and marking a row sent are separate actions. A crash in between can produce another delivery. The receiver therefore checks business identity even when the transport has its own duplicate protection.

### 2. Verify the original and select the reviewer

Review looks up the original over HTTPS before admitting a request. It uses the **movement ID** as the request ID and tracks the **message ID** separately. A second message about the same movement can describe a later owner revision. It must not create a second workflow. A valid update while pending retains the first reviewer. Conflicting evidence cannot silently replace the original.

Review compiles both YAML releases on startup. At intake it stores the version and digest with the request. Later it selects that version, verifies the digest and calls the SDK.

```csharp
var decision = WorkflowMachine.Decide(plan, request.Status, signal);
```

For this check-in the stored state starts at `Submitted`. The missing manager selects the `admin` signal. The result is `PendingAdminApproval`, shown as **Admin review** on the board. A valid manager selects `manager` instead. An unknown or self-assigned manager leaves a restricted case for investigation.

**Why can a viewer see a row but still fail to approve it?** Review filters the list by office, subject and manager visibility. The action endpoint separately checks the current assignment. Changing the dropdown or reusing a stale request cannot grant permission. With **Extended** release 2, a manager assignment also receives a reminder after 30 seconds by default and transfers to administrators after 120 seconds. The worker evaluates `escalate` for that transfer. Standard release 1 has no such transition.

### 3. Reserve the decision before making the HTTP call

The board sends `POST /api/requests/{id}/action` to Review with the current review revision, a signal and a reason. Review returns `403` for an unassigned actor and `409` for a stale revision or an action already in progress. Rejection requires a nonblank reason of at most 300 characters.

An allowed `approve` signal proposes `Approved`. Review saves the exact command, selected binding, decision key, operation ID and attempt ID, marks the operation `InProgress` and increments its revision. It commits this local transaction **before** making the remote call. Another reviewer cannot reserve the same pending revision while the network call is in flight.

### 4. Apply the change and confirm the receipt

Attendance checks the actor, original referral, correlation and owner revision. It commits the choice, day count, effect and notice counters, original invocation and receipt together. Approval leaves the day counted. Rejection removes the provisional count. Either choice is one committed decision.

Review accepts a matching receipt only for the outstanding decision and expected next owner revision. It then sets the terminal status, stores the receipt, clears pending timers and marks the operation `Succeeded`.

| Moment | Review workflow status | Review operation | Attendance status | Effects |
| --- | --- | --- | --- | --- |
| Request admitted | `PendingAdminApproval` | `Pending` | `Pending` | 0 |
| Choice reserved | `PendingAdminApproval` | `InProgress` | `Pending` | 0 |
| Owner committed, reply in transit | `PendingAdminApproval` | `InProgress` | `Approved` | 1 |
| Receipt confirmed | `Approved` | `Succeeded` | `Approved` | 1 |

These are logical points in time. A fast response can pass through the middle rows between screen refreshes. Review's revision protects the action on the board. Attendance's revision protects the movement. They advance independently.

## What if the reply disappears?

Try **lost-response** with **manager**. The sample deliberately raises an unavailable error **after** the owner commits. This lets you test the ambiguous result without breaking your network.

```mermaid
sequenceDiagram
    participant R as Review
    participant A as Attendance
    R->>R: Save reservation
    R->>A: Invoke with saved choice and key
    A->>A: Commit effect and receipt
    A--xR: Response lost
    R->>R: Keep workflow open and mark Unconfirmed
    R->>A: Read receipt for the original input
    A-->>R: Return stored receipt
    R->>R: Mark Succeeded and record Receipt recovered
```

The same binding and stored command support two different operations. This is the branch in the sample's `AttendanceClient.ContactAsync`.

```csharp
return send
    ? await client.InvokeAsync(binding, reservation.Input, reservation.Call, ct)
    : await client.ReadReceiptAsync(binding, reservation.Input, reservation.Call, ct);
```

The worker checks a due reservation by reading first. A lookup cannot apply the decision. Follow the evidence before choosing what to do next.

| Observation | What Review does |
| --- | --- |
| Matching receipt and expected outcome | Records **Receipt recovered** and closes the request. |
| Timeout or missing evidence | Keeps the outcome uncertain and schedules bounded checks. A missing receipt alone cannot authorize another write. |
| Explicit `NoEffect` response for this attempt | Records the refusal. A subsequent pending lookup can allow a new attempt with the same command and key, subject to retry limits. |
| Conflict, forbidden call, incompatible receipt or exhausted checks | Stops automatic processing with `Failed`. An assigned reviewer's manual recovery starts with another receipt read. |

The automatic check delays are 5, 15 and 30 seconds. The automatic send limit is four attempts. A new attempt has its own ID. Replaying an identical committed choice returns the original receipt. Reusing its key with a changed choice conflicts.

### Read Trace like a developer

- **Movement / request** connects the two business records. **Correlation** connects the events. **Referral message** identifies the original cause.
- **Application**, **Service ID**, **Remote operation** and **Contract version** identify the destination. For a decision, expect `attendance`, `movements`, `presence.apply-decision` and `1`.
- **Operation ID** identifies the command. **Attempt ID** identifies a transmission. Compare **Decision key** with **Receipt key** to verify that the owner confirmed the reserved choice.
- Check **Attendance effects** separately from **Receipt checks**. Recovering a reply can increase the number of checks while the effect count stays at one. A missing owner projection leaves fields blank. Check reachability and access before interpreting a blank as zero.

## Use the pattern in your application

Start with one command and its receipt. Define the business key, authorized actor, valid revision and effect before choosing a transport. Then decide which transaction saves each fact.

1. **Business host** — save the original and its publication together. Give the command and its receipt reader the same stable service and operation identity. Persist the receipt with the effect.
2. **Review host** — verify the original, bind a versioned plan and enforce visibility separately from assignment. Reserve an immutable decision before contacting the owner.
3. **Deployment** — replace the demo roster, local trust and SQLite transport with choices appropriate for your environment. Restrict discovery, invocation and receipt access independently. Protect the stored command and keep evidence for the permitted replay period.
4. **Acceptance** — repeat the referral, race two reviewers, interrupt the reply after commit and restart the caller. Verify one request and one business effect for the successful case.

### Where to inspect the implementation

| Question | Sample source |
| --- | --- |
| How do registration and enrollment work? | [Attendance startup](src/Attendance.Api/Program.cs) · [Review startup](src/Review.Api/Program.cs) · [Trust and pins](src/DemoTrust.cs) |
| How does a check-in reach the queue? | [Staging](src/Attendance.Api/Movements/ReferralSender.cs) · [Dispatch](src/Attendance.Api/Movements/ReferralPublisher.cs) |
| How does intake choose a plan and a person? | [Referral handler](src/Review.Api/Requests/ReferralHandler.cs) · [Workflow rules](src/Review.Api/Requests/WorkflowRules.cs) · [Reviewer policy](src/Review.Api/Requests/Reviewers.cs) · [Worker](src/Review.Api/Timing/ReviewWorker.cs) |
| How does a decision survive a lost response? | [Reservation and recovery](src/Review.Api/Requests/ReviewService.cs) · [Peer client](src/Review.Api/Requests/AttendanceClient.cs) · [Command and receipt reader](src/Attendance.Api/Movements/MovementOperations.cs) · [Owner transaction](src/Attendance.Api/Movements/MovementService.cs) |

[Back to the board](README.md) · [Follow the source step by step](walkthrough.md) · [Run the automated checks](README.md#verify)
