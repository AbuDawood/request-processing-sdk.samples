# Attendance walkthrough

[Run the sample](README.md#start-the-board) · [Jump to adaptation](#adapt-the-flow)

Follow two synthetic check-ins through the same services. See who can approve each one and prove that each decision took effect once. [How Attendance works](how-it-works.md) explains the design, transactions and recovery protocol in this repository.

Choose a path through the same exercise.

- **Browser** — follow the board instructions. The C# blocks show how the running hosts implement the behavior. They use the types and dependencies in the linked files.
- **PowerShell 7** — run steps 1–3 from the Attendance directory. After starting both hosts, keep a third PowerShell terminal open for the remaining commands. Each block reuses variables from earlier steps. Use a fresh local run. Steps 5 and 8 create and approve one synthetic request. Skip the equivalent button clicks for that request. Step 9 uses a separate lost-response scenario.

The sample is complete. Search for a TODO marker to jump to the corresponding implementation. You can finish this walkthrough without editing a file.

- [ ] [TODO-SDK-01 · Prepare the two hosts](#todo-sdk-01)
- [ ] [TODO-SDK-02 · Choose the smallest package set](#todo-sdk-02)
- [ ] [TODO-SDK-03 · Initialize the stores](#todo-sdk-03)
- [ ] [TODO-SDK-04 · Give each service an identity](#todo-sdk-04)
- [ ] [TODO-SDK-05 · Declare operations and refer a movement](#todo-sdk-05)
- [ ] [TODO-SDK-06 · Pin the workflow for this request](#todo-sdk-06)
- [ ] [TODO-SDK-07 · Decide who may act and when](#todo-sdk-07)
- [ ] [TODO-SDK-08 · Reserve a choice and ask the owner](#todo-sdk-08)
- [ ] [TODO-SDK-09 · Recover a lost reply](#todo-sdk-09)
- [ ] [TODO-SDK-10 · Verify the effect on Trace](#todo-sdk-10)

## TODO-SDK-01

### Prepare the two hosts

Run [setup.ps1](setup.ps1) once from this directory with PowerShell 7, a .NET SDK supporting .NET 10 and `.slnx`, and ASP.NET Core 10. If you followed the [startup guide](README.md#start-the-board), the build is already complete.

```powershell
./setup.ps1
```

**Check** that both projects build and the board's two vendor files pass their hash checks. The script restores from NuGet.org and obtains React and ReactDOM 18.3.1 from jsDelivr.

**If setup stops**, confirm network access to both sources and check `dotnet --list-runtimes`. Keep the digest check enabled.

[SDK packages and target framework](https://github.com/AbuDawood/request-processing-sdk.public)

[← Run the board](README.md#start-the-board) · [Checklist](#attendance-walkthrough) · [TODO-SDK-02 →](#todo-sdk-02)

## TODO-SDK-02

### Choose the smallest package set

Read the version in [Directory.Build.props](../../Directory.Build.props). Compare [Attendance.Api](src/Attendance.Api/Attendance.Api.csproj) with [Review.Api](src/Review.Api/Review.Api.csproj). Both need RemoteCapability. Only Review evaluates workflows.

```powershell
dotnet list AttendanceSample.slnx package --no-restore
```

**Check** that the resolved RequestProcessing packages are `1.0.0`. The command reads the last restore. The brackets around `$(RequestProcessingSdkVersion)` in each project request an exact version.

Both hosts use the same version property. This is the complete Workflow dependency in Review's project file.

```xml
<PackageReference Include="RequestProcessing.Core.Workflow" Version="[$(RequestProcessingSdkVersion)]" />
```

The pin tells NuGet which API the compiled host expects. Attendance has no workflow evaluator, so it can expose its service without this reference.

**If the versions differ**, check for a local MSBuild override and rerun setup with the committed default.

[SDK release and package verification](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/RELEASE.md)

[← TODO-SDK-01](#todo-sdk-01) · [Checklist](#attendance-walkthrough) · [TODO-SDK-03 →](#todo-sdk-03)

## TODO-SDK-03

### Initialize the stores

On a stopped, freshly built pair, use [run.ps1](run.ps1) to initialize both hosts. Skip this command when they are already running.

```powershell
./run.ps1 -Setup
```

[Attendance startup](src/Attendance.Api/Program.cs) migrates `attendance.db`. [Review startup](src/Review.Api/Program.cs) migrates `inbox.db`. Wolverine uses `messages.db` for local transport. The pair also needs its own test identities, trust and listener certificates.

**Check** the run directory, then [start the two terminals](README.md#start-the-board). The default board is [port 5181](http://127.0.0.1:5181/).

**PowerShell check.** After both terminals are serving, confirm which pair you reached. Change `$port` if you chose a different base. Both health responses report the same base port and run name.

```powershell
$port = 5180
$review = "http://127.0.0.1:$($port + 1)"
$ownerHealth = Invoke-RestMethod "http://127.0.0.1:$port/health"
$reviewHealth = Invoke-RestMethod "$review/health"
if ($ownerHealth.host -ne 'Attendance' -or $reviewHealth.host -ne 'Review' -or
    $ownerHealth.name -ne $reviewHealth.name -or
    $ownerHealth.port -ne $port -or $reviewHealth.port -ne $port) {
    throw 'Check the run names and ports in both terminals.'
}
$ownerHealth, $reviewHealth | Format-Table host, name, port
```

**If a lock or port is busy**, leave the other pair running and [choose a fresh name and four free ports](README.md#isolate-runs). Use the same settings for setup and both starts.

[Optional SQL Server storage](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/Workflow/src/RequestProcessing.Core.Workflow.SqlServer/README.md)

[← TODO-SDK-02](#todo-sdk-02) · [Checklist](#attendance-walkthrough) · [TODO-SDK-04 →](#todo-sdk-04)

## TODO-SDK-04

### Give each service an identity

In [Attendance startup](src/Attendance.Api/Program.cs), the host registers the server, its miniapp and both service declarations together. The names come from [DemoTrust](src/DemoTrust.cs). This is the complete registration.

```csharp
var catalogue = builder.Services.AddRemoteCapability(DemoTrust.EnvironmentId, DemoTrust.Server, server =>
    server.AddApplication(DemoTrust.Application, application =>
    {
        application.AddService(DemoTrust.Referrals, ReferralSender.Declare);
        application.AddService(DemoTrust.Movements, MovementOperations.Declare);
    }));
```

The resulting `catalogue.Digest` identifies the declared contracts during setup. Review later selects a service, operation and version from that catalogue. Changing the host's port changes the network destination. Renaming a service changes the contract selection. See [how the two addresses fit together](how-it-works.md#how-do-the-hosts-find-each-other).

**Check** the registration hierarchy. The server is `timekeeping`, the miniapp is `attendance` and its distinct service IDs are `referrals` and `movements`. Each operation and version belongs to one service.

**If a binding fails**, compare the original service ID and operation version with the advertised catalogue and grants. A new address alone cannot fix an identity mismatch.

[RemoteCapability registration and routing](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/RemoteCapability/README.md)

[← TODO-SDK-03](#todo-sdk-03) · [Checklist](#attendance-walkthrough) · [TODO-SDK-05 →](#todo-sdk-05)

## TODO-SDK-05

### Declare operations and refer a movement

The `movements` service has a selected read and a command. Here is the declaration from [MovementOperations](src/Attendance.Api/Movements/MovementOperations.cs), with the teaching comment omitted.

```csharp
internal static void Declare(RemoteService service)
{
    service.Query<Selection, MovementView, Reader>("movement.read", 1, RestOperation.Selected);
    service.Command<ApplyDecision, Receipt, Writer, ReceiptReader>("presence.apply-decision", 1, RestOperation.Execute);
}
```

The first line maps a selection to a safe movement view through `Reader`. The second maps a decision to a receipt. `Writer` changes the movement. `ReceiptReader` answers whether the change already happened. Keeping those paths separate matters in step 9.

A new movement starts on the other service. [ReferralSender](src/Attendance.Api/Movements/ReferralSender.cs) stages `presence.referred` inside the movement transaction. [The publisher](src/Attendance.Api/Movements/ReferralPublisher.cs) forwards the committed row to the `presence` queue. [ReferralHandler](src/Review.Api/Requests/ReferralHandler.cs) calls `presence.original` over HTTPS to verify the message.

**Browser.** [Start a manual no-manager batch](README.md#approve-one-check-in). Leave the request pending.

**PowerShell alternative.** Create a one-item batch and use the returned run ID to find only your request. The wait allows time for asynchronous delivery. The header selects an identity in this local demo.

```powershell
$admin = @{ 'X-Admin-Id' = 'admin' }
function New-AttendanceExample {
    param([ValidateSet('no-manager', 'lost-response')][string]$Scenario)
    $batch = @{
        limit = 1; seed = 47; mode = 'manual'; version = 1
        cap = 100; rate = 2; delay = 0
        weights = @{ $Scenario = 1 }
    } | ConvertTo-Json
    $run = Invoke-RestMethod "$review/api/simulation" -Method Post -Headers $admin -ContentType 'application/json' -Body $batch
    if (-not $run.id) { throw 'The simulator did not return a run ID.' }
    $deadline = (Get-Date).AddSeconds(30)
    do {
        $inbox = Invoke-RestMethod "$review/api/requests?run=$($run.id)" -Headers $admin
        if ($inbox.total -gt 0) { break }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    if ($inbox.total -ne 1) { throw 'Expected one request in this run. Check intake.' }
    return "$review/api/requests/$($inbox.rows[0].id)"
}
$requestUrl = New-AttendanceExample 'no-manager'
$pending = Invoke-RestMethod $requestUrl -Headers $admin
$pending | Select-Object employee, status, operation, revision, ownerRevision
```

**Check** for `PendingAdminApproval` and `Pending`. Keep the request open for steps 6–8. One movement should have one review, even if the referral arrives again.

**If Inbox stays empty**, resume intake, select `admin` and check both hosts. Trace the original read and its `referrals` grant before creating another movement.

[Publishing and querying through RemoteCapability](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/RemoteCapability/README.md)

[← TODO-SDK-04](#todo-sdk-04) · [Checklist](#attendance-walkthrough) · [TODO-SDK-06 →](#todo-sdk-06)

## TODO-SDK-06

### Pin the workflow for this request

Compare [Standard](src/Review.Api/review-1.yaml) and [Extended](src/Review.Api/review-2.yaml). [WorkflowRules](src/Review.Api/Requests/WorkflowRules.cs) compiles both at startup. [Intake](src/Review.Api/Requests/ReferralHandler.cs) saves the selected version and digest. This entire method explains how later signals keep the same meaning.

```csharp
internal WorkflowDecision Evaluate(ReviewRequest request, string signal)
{
    var plan = plans[request.Version];
    if (plan.Digest != request.Digest)
        throw new InvalidDataException("Pinned release changed");
    var start = Stopwatch.GetTimestamp();
    var decision = WorkflowMachine.Decide(plan, request.Status, signal);
    Measurements.Add("SDK decide", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    return decision;
}
```

The method returns a proposed transition. It has no database write. The host decides whether to accept it. Follow the exact input and output of the first two evaluations for this item.

| Stored state | Signal | Proposed state | When Review saves the new state |
| --- | --- | --- | --- |
| `Submitted` | `admin` | `PendingAdminApproval` | After verifying the original referral |
| `PendingAdminApproval` | `approve` | `Approved` | After a matching owner receipt |

**Check** the pending item against the first row. The second row is what you will request in step 8. Only version 2 adds `escalate` from the manager state.

**If the digest differs**, restore the original definition for existing requests. Give revised behavior a distinct version.

[Publication definition](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/docs/contracts/workflow/v1/examples/publication.yaml)

[← TODO-SDK-05](#todo-sdk-05) · [Checklist](#attendance-walkthrough) · [TODO-SDK-07 →](#todo-sdk-07)

## TODO-SDK-07

### Decide who may act and when

[Reviewers](src/Review.Api/Requests/Reviewers.cs) first limits which rows the actor may see. Here is its separate assignment rule, called again on the server when the user acts.

```csharp
internal static bool Assigned(ReviewRequest r, string actor) =>
    People.TryGetValue(actor, out var person) && person.Office == r.Organization && actor != r.Subject &&
    (r.Status == "PendingManagerApproval" && person.Role == "Manager" && r.Manager == actor ||
     r.Status == "PendingAdminApproval" && person.Role == "Admin");
```

For this request, the viewer and administrator belong to the same office. Only the administrator satisfies the second branch. Try the role switch in the browser, or read the same URL twice.

```powershell
$viewer = @{ 'X-Admin-Id' = 'viewer' }
$limited = Invoke-RestMethod $requestUrl -Headers $viewer
$pending | Select-Object id, canAct, status
$limited | Select-Object id, canAct, status
```

**Check** for the same ID and status, with `canAct` true for the administrator and false for the viewer. The viewer also gets no movement details.

**Try a deadline separately.** Set **Release** to **Extended** (version 2), keep manual review and create a request with a manager. [ReviewWorker](src/Review.Api/Timing/ReviewWorker.cs) sends reminders every 30 seconds by default. At 120 seconds it evaluates `escalate` and transfers the action to an administrator.

**If reminders never appear**, verify the release and manager assignment. A `no-manager` request has no manager deadline.

[SDK task activation tests](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/Workflow/test/RequestProcessing.Core.Workflow.UnitTests/HumanTasks/TaskActivationTests.cs)

[← TODO-SDK-06](#todo-sdk-06) · [Checklist](#attendance-walkthrough) · [TODO-SDK-08 →](#todo-sdk-08)

## TODO-SDK-08

### Reserve a choice and ask the owner

**Browser.** As `admin`, reopen the pending `no-manager` item and choose **Approve**.

**PowerShell alternative.** Send the revision you just read. This function posts to Review's local action endpoint. Use it only with the synthetic request created in step 5. A second call is unnecessary.

```powershell
function Approve-AttendanceExample {
    param([string]$Url, [hashtable]$Actor, $Request)
    if (-not $Request.canAct -or $Request.operation -ne 'Pending' -or
        $Url -ne "$review/api/requests/$($Request.id)") {
        throw 'Reload the request and verify the assignment.'
    }
    $choice = @{ revision = $Request.revision; signal = 'approve'; reason = $null }
    Invoke-RestMethod "$Url/action" -Method Post -Headers $Actor -ContentType 'application/json' -Body ($choice | ConvertTo-Json)
}
$accepted = Approve-AttendanceExample $requestUrl $admin $pending
$accepted | Select-Object key, operation
```

[ReviewService](src/Review.Api/Requests/ReviewService.cs) checks the actor, displayed revision and signal in one transaction. If the proposed state is terminal, the host builds the command. This method saves the information needed to recover after a crash. Its caller commits the transaction before invoking Attendance.

```csharp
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
```

The response identifies the reserved decision. Check the stored outcome separately. [MovementService](src/Attendance.Api/Movements/MovementService.cs) changes the day count and stores the receipt in the same owner transaction. Only after verifying that receipt can Review close the workflow.

**Check History** for **Confirmed**. For the opposite outcome, use a separate `rejected` item as `manager` and supply a reason before choosing **Reject**.

**If the revision is stale**, reopen the request to see the latest assignment and outcome. Never submit a replacement decision just to clear an uncertain status.

[Remote commands and receipts](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/RemoteCapability/README.md)

[← TODO-SDK-07](#todo-sdk-07) · [Checklist](#attendance-walkthrough) · [TODO-SDK-09 →](#todo-sdk-09)

## TODO-SDK-09

### Recover a lost reply

**Browser.** Follow the [lost-response exercise](README.md#recover-a-lost-reply).

**PowerShell alternative.** Keep the administrator's original request for comparison. Create a second item and approve it as the assigned manager. This time Attendance commits the effect and deliberately interrupts the reply.

```powershell
$lostUrl = New-AttendanceExample 'lost-response'
$manager = @{ 'X-Admin-Id' = 'manager' }
$assigned = Invoke-RestMethod $lostUrl -Headers $manager
$lostChoice = Approve-AttendanceExample $lostUrl $manager $assigned
$until = (Get-Date).AddSeconds(45)
do {
    $recovered = Invoke-RestMethod $lostUrl -Headers $admin
    if ($recovered.operation -in 'Succeeded', 'Failed') { break }
    Start-Sleep -Seconds 1
} while ((Get-Date) -lt $until)
$recovered.history | Select-Object event, status, operation
```

This is the complete dispatch method from [AttendanceClient](src/Review.Api/Requests/AttendanceClient.cs), with the teaching comment omitted. It refuses a different binding before either path. A worker preparing recovery calls it with `send` set to `false`.

```csharp
internal async Task<Receipt> ContactAsync(DecisionReservation reservation, bool send, CancellationToken ct)
{
    var binding = await BindAsync<ApplyDecision, Receipt>(DemoTrust.Movements, Operation, ct);
    if (binding.Pin != reservation.Pin)
        throw new RemoteFailure(RemoteError.Conflict);
    return send
        ? await client.InvokeAsync(binding, reservation.Input, reservation.Call, ct)
        : await client.ReadReceiptAsync(binding, reservation.Input, reservation.Call, ct);
}
```

**Check** for the transition through `Unconfirmed` to **Receipt recovered**. The receipt lookup reuses the original request body and key. The worker can reconcile the decision even if the browser closes. See [when a resend is permissible](how-it-works.md#what-if-the-reply-disappears).

**If the result stays uncertain**, restore access to the original owner and verify its binding. Keep the business key and input. A missing response is insufficient evidence to repeat the effect.

[Remote receipt reader](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/RemoteCapability/README.md)

[← TODO-SDK-08](#todo-sdk-08) · [Checklist](#attendance-walkthrough) · [TODO-SDK-10 →](#todo-sdk-10)

## TODO-SDK-10

### Verify the effect on Trace

Select the recovered request and open **Trace**. The [board](src/Review.Api/wwwroot/board.js) combines the reservation and stored receipt in Review with the movement projection returned by Attendance. You can check those records directly.

```powershell
$normal = Invoke-RestMethod $requestUrl -Headers $admin
$recovered = Invoke-RestMethod $lostUrl -Headers $admin
foreach ($item in @($normal, $recovered)) {
    if ($item.operation -ne 'Succeeded' -or -not $item.receipt.key -or
        $item.decisionKey -ne $item.receipt.key -or $item.movement.effects -ne 1) {
        throw "Check the receipt and owner state for $($item.id)."
    }
    [pscustomobject]@{
        Scenario = $item.scenario
        Service = $item.binding.serviceId
        Outcome = $item.status
        Effects = $item.movement.effects
        ReceiptChecks = $item.checks
    }
}
```

**Expected on a fresh, healthy pair**

| Scenario | Service | Outcome | Effects | Receipt checks |
| --- | --- | --- | --- | --- |
| `no-manager` | `movements` | `Approved` | 1 | 0 |
| `lost-response` | `movements` | `Approved` | 1 | At least 1 |

The lost-response case needs more evidence, even though the business result is identical. In **Trace**, check `presence.apply-decision` version 1 and compare **Decision key** with **Receipt key**. Each pair must match within its own request. Keys from different requests should differ.

**If fields are missing**, select the same request under an authorized identity and confirm that Attendance is reachable. A blank effect count does not prove zero effects.

[RemoteCapability contract](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/RemoteCapability/README.md)

[← TODO-SDK-09](#todo-sdk-09) · [Checklist](#attendance-walkthrough) · [Adapt the flow →](#adapt-the-flow)

## Adapt the flow

Sketch a purchase request using the same boundaries. Before changing code, fill in one example row of data for each choice.

| Decision | Example for a purchase request |
| --- | --- |
| Who owns the effect? | Purchasing saves a purchase decision and its receipt in one transaction. Review saves assignment, release and attempt history separately. |
| What identifies each operation? | The `purchasing` miniapp exposes `referrals` for original reads and `orders` for `order.apply-decision` version 1. Enroll peers and grant only the required calls. |
| Who can activate and act? | A release owner activates a reviewed definition for new requests. Authenticate reviewers and require a budget holder outside the submitter's identity. |
| What can change? | A submitted order enters budget review, then ends approved or rejected. Pin a release and define an escalation deadline only if required. |
| How does recovery work? | Save the order ID, choice, key and binding before sending. Read the original receipt after a timeout. Keep conflicting evidence for reconciliation. |

Test a repeated referral, an unauthorized reviewer, two competing decisions and a lost reply. State the expected owner effect count for each before running it. Replace synthetic identities and local certificates before using real records.

[← TODO-SDK-10](#todo-sdk-10) · [Run verification](README.md#verify) · [Explore the SDK](https://github.com/AbuDawood/request-processing-sdk.public)
