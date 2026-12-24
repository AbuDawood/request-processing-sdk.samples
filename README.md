# Request Processing SDK samples

Each topic is an independent .NET application. Follow its setup guide from inside the topic directory. The examples use exact NuGet package versions and synthetic data. The [shared SDK version](Directory.Build.props) applies to every topic. Restore requires that version to be available from your package source.

| Topic | What to try | SDK version | Requirements |
| --- | --- | --- | --- |
| [Attendance review](samples/attendance-review/README.md) | Route a check-in to a reviewer, inspect the service ID and recover a lost reply through a receipt. | [SDK pin](Directory.Build.props) | .NET 10, PowerShell 7 and four loopback ports. Run `./setup.ps1` and `./run.ps1 -Setup`, then start both hosts as described in the guide. |
