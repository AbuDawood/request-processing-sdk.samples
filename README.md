# Request Processing samples

Run a complete review with the [published .NET SDK](https://github.com/AbuDawood/request-processing-sdk.public). Each sample keeps its own startup guide, source and verification steps together.

## Start with Attendance

[Run Attendance review](samples/attendance-review/README.md) · [How the two hosts work](samples/attendance-review/how-it-works.md) · [Follow the ten TODO steps](samples/attendance-review/walkthrough.md) · [Check the package version](Directory.Build.props)

1. **See a decision.** Generate one synthetic check-in, inspect it as a viewer and approve it as an administrator.
2. **Lose a response.** Ask the original service for its receipt and check that the decision took effect once.
3. **Understand the integration.** Follow the transactions, service calls, reviewer rules and failure cases in the technical guide.
4. **Try the API.** Run the PowerShell walkthrough to submit two requests and check the resulting receipts.

Use PowerShell 7, a .NET SDK with .NET 10 and `.slnx` support, ASP.NET Core 10, four free loopback ports and network access for setup. Both hosts run locally with SQLite. The [verification section](samples/attendance-review/README.md#verify) lists the extra tools for automated tests.
