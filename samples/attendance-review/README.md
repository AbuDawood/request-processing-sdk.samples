# Attendance review

Run a synthetic check-in through two .NET 10 services. Approve it in a browser, inspect which service performed the decision and see how the client recovers when the response is lost.

| Host | Owns | [Pinned SDK packages](../../Directory.Build.props) |
| --- | --- | --- |
| Attendance.Api | Check-ins, check-outs, original decisions and receipts | RequestProcessing.Core.RemoteCapability |
| Review.Api | Workflow state, reviewer assignment, timers, history and the React board | RequestProcessing.Core.RemoteCapability and RequestProcessing.Core.Workflow |

## Start the board

Use PowerShell 7 and a .NET SDK supporting .NET 10 and `.slnx`, with the ASP.NET Core 10 runtime. Start in the directory containing this guide. Setup restores the pinned packages from NuGet.org, downloads React and ReactDOM 18.3.1 from jsDelivr and checks both file digests. The two hosts run on one machine with local SQLite storage.

```powershell
./setup.ps1
./run.ps1 -Setup
```

Start each host in its own terminal from the same directory. Keep Attendance running while starting Review.

```powershell
./run.ps1 Attendance
```

```powershell
./run.ps1 Review
```

Open [the review board](http://127.0.0.1:5181/). First use can take a few seconds while the message handlers initialize.

## Follow a decision

1. As **admin**, open **Simulator**. Select a batch size of 1, manual review and the `no-manager` scenario. Choose **Start batch**.
2. In **Inbox**, open the generated request. Switch to **viewer** and select it again. No action is available. Switch back to **admin**, reopen it and select **Approve**.
3. Open **History** to see the confirmation. In **Trace**, compare the service ID, decision key, receipt and effect count. The attendance owner should apply one decision.
4. Start a manual `lost-response` batch. Switch to **manager** and approve the new item. **Unconfirmed** means the reply is missing. Review checks the original receipt before resolving the status. Look for **Receipt recovered** in the history.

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

Use Python 3.10 or newer with assertions enabled. Each test invocation starts its own pair, reserves a fresh run directory and stops its child processes. Set `DEMO_PORT` to the first of four available ports if the default block starting at 5620 is in use.

```powershell
python -B tests/verify.py --smoke
python -B tests/verify.py
```

The smoke test exercises service routing, unauthorized actions, duplicate events, receipt recovery, resource conflicts, restart and disabled grants. The longer suite covers additional routing, timer and outage cases. The optional `--load` run also exercises larger batches.

For the optional browser test, install Node.js, Playwright and Microsoft Edge. Start a fresh pair using the commands above, with no existing items on the board. Match `BOARD_RUN` and `BOARD_URL` to that run.

```powershell
$env:BOARD_RUN = 'demo-serviceid'
$env:BOARD_URL = 'http://127.0.0.1:5181/'
node tests/board.cjs
```
