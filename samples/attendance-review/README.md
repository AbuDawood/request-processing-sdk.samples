# Attendance review

Run a synthetic check-in through two .NET 10 services. Approve it in a browser, inspect which service performed the decision and see how the client recovers when the response is lost.

[Start the board](#start-the-board) · [Approve a check-in](#approve-one-check-in) · [Recover a lost reply](#recover-a-lost-reply) · [How it works](how-it-works.md) · [Try the API step by step](walkthrough.md)

| Host | Owns | [Pinned SDK packages](../../Directory.Build.props) |
| --- | --- | --- |
| Attendance.Api | Check-ins, check-outs, original decisions and receipts | RequestProcessing.Core.RemoteCapability |
| Review.Api | Workflow state, reviewer assignment, timers, history and the React board | RequestProcessing.Core.RemoteCapability and RequestProcessing.Core.Workflow |

## Start the board

Use PowerShell 7 and a .NET SDK supporting .NET 10 and `.slnx`, with the ASP.NET Core 10 runtime. From the repository root, run `cd samples/attendance-review`. Use this directory in both terminals. Setup restores the pinned packages from NuGet.org, downloads React and ReactDOM 18.3.1 from jsDelivr and checks both file digests. The two hosts run on one machine with local SQLite storage.

```powershell
./setup.ps1
./run.ps1 -Setup
```

Start each host in its own terminal from the same directory. Keep Attendance running while starting Review.

**Terminal 1** · Attendance owner

```powershell
./run.ps1 Attendance
```

**Terminal 2** · Review board

```powershell
./run.ps1 Review
```

Open [the review board](http://127.0.0.1:5181/). First use can take a few seconds while the message handlers initialize.

## Approve one check-in

Leave **Release** on **Standard** (version 1) for the first walkthrough. All names and records are synthetic. The three unedited images below come from the [Attendance build at db37cb4](https://github.com/AbuDawood/request-processing-sdk.samples/tree/db37cb4063ba16f872efed749ea2acdec778aaf9/samples/attendance-review).

1. As **admin**, open **Simulator**. Set **Batch size** to **1**, **Reviewers** to **manual** and **Scenario** to `no-manager`. Choose **Start batch**. If intake is paused, resume it.

![Simulator with one manual no-manager movement selected](images/simulator.png)

*Attendance db37cb4 · Edge 1360 × 900 · admin → Simulator · synthetic no-manager batch before start · unedited.*

2. In **Inbox**, select the new request. Check that the status is **Admin review** and the operation is **Pending**. Switch to **viewer** and reopen the same request. The action and private indicator disappear. Return to **admin** and reopen it.

![Request details for a check-in awaiting administrator approval](images/request-details.png)

*Attendance db37cb4 · Edge 1360 × 900 · admin → Inbox → Request details · synthetic no-manager check-in · unedited.*

3. Choose **Approve**. Open **History** and look for **Confirmed**. In **Trace**, compare **Decision key** and **Receipt key**. They should match. Look for **Attendance effects** equal to **1**.

![Trace showing the movements service, decision and receipt keys and one attendance effect](images/trace.png)

*Attendance db37cb4 · Edge 1360 × 900 · admin → Request details → Approve → History → Trace · synthetic no-manager approval · unedited.*

## Recover a lost reply

Return to **Simulator** as **admin**. Create a second manual batch of one with `lost-response`. Switch to **manager**, open the new request and approve it. Attendance commits the choice and the response is interrupted. Review briefly shows **Unconfirmed**, then reads the original receipt. Look for **Receipt recovered** in **History** and check for one effect on **Trace**.

To try rejection, start a fresh `rejected` item as **admin**, switch to **manager** and enter a reason to enable **Reject**.

| Symptom | What to check |
| --- | --- |
| The board does not load | Keep both terminals open. Check the chosen run and open the Review HTTP port, one above the base port. |
| No new item | Resume intake. Select the correct reviewer and reopen Inbox. Check the Attendance terminal for setup errors. |
| No action available | Check the current role and assignment. The viewer can inspect a request without deciding it. |
| The call stays unconfirmed | Keep both hosts running and inspect the original decision key. [Follow the receipt lookup](walkthrough.md#todo-sdk-09). |

## Trace the implementation

[How an Attendance decision works](how-it-works.md) explains the full transaction sequence and why a timeout can follow a successful decision. Read the [state table](how-it-works.md#4-apply-the-change-and-confirm-the-receipt) or [diagnose a missing response](how-it-works.md#what-if-the-reply-disappears).

[Follow the ten TODO steps](walkthrough.md) to run the same two scenarios in PowerShell and inspect the actual service registrations, workflow evaluation, assignment checks, reservation and receipt logic. For a shorter path, jump to [service registration](walkthrough.md#todo-sdk-04), [workflow selection](walkthrough.md#todo-sdk-06) or [adapting the sample](walkthrough.md#adapt-the-flow).

The two hosts exchange referrals via Wolverine's local SQLite transport. Review calls Attendance directly over HTTPS for the original record, movement details, decisions and receipts. The board runs on the local Review HTTP port. No gateway runs in this sample. See [the SDK's peer configuration](https://github.com/AbuDawood/request-processing-sdk.public/blob/main/src/Core/RemoteCapability/README.md) for enrollment and gateway addresses.

### Service identities

The `attendance` application advertises two services under one enrollment. A call identifies its service, operation and version.

| Service ID | Version 1 operations |
| --- | --- |
| `referrals` | Publish `presence.referred` and verify the original through `presence.original`. |
| `movements` | Read `movement.read`, invoke `presence.apply-decision` and check its receipt. |

For example, an approval uses `remote/v1/attendance/movements/presence.apply-decision/1/invoke`. The receipt endpoint uses the same path ending in `/receipt`. A duplicate referral must resolve to the same workflow. The attendance service keeps the original decision key and effect together.

## Isolate runs

- The default run uses four consecutive IPv4 loopback ports. Port 5180 serves the simulator and 5181 serves the board. The HTTPS endpoints use 5182 and 5183. For a separate pair, pass `-Run second -Port 5280` to **all three** `run.ps1` commands. Open the second board on port 5281.
- Each pair uses `.local/runs/<name>/` for trust data, keys, listener certificates, bindings, locks, `attendance.db`, `inbox.db` and Wolverine's `messages.db`. Keep this directory private. Each host checks its original ports and holds an exclusive lock. Use a new run when the seven-day test certificates expire.
- The role selector sends synthetic identities through `X-Admin-Id`. Use this demonstration only on loopback with simulated records. Keep it separate from production identities and services.
- Stop each host with Ctrl+C. Restart with the same command to keep existing data. To start fresh, choose a new run name. Run setup again with both hosts stopped after rebuilding.

## Verify

The following tools are optional for the interactive walkthrough.

Use Python 3.10 or newer with assertions enabled. Each test invocation starts its own pair, reserves a fresh run directory and stops its child processes. Set `DEMO_PORT` to the first of four available ports if the default block starting at 5620 is in use.

```powershell
python -B tests/verify.py --smoke
python -B tests/verify.py
```

The smoke test exercises service routing, unauthorized actions, duplicate events, receipt recovery, resource conflicts, restart and disabled grants. The longer suite covers additional routing, timer and outage cases. The optional `--load` run also exercises larger batches.

For the optional browser test, install Node.js, Playwright and Microsoft Edge. Check that `node -p "require.resolve('playwright')"` finds the package from this directory. Start a fresh pair using the commands above, with no existing items on the board. Match `BOARD_RUN` and `BOARD_URL` to that run.

```powershell
$env:BOARD_RUN = 'demo-serviceid'
$env:BOARD_URL = 'http://127.0.0.1:5181/'
node tests/board.cjs
```
