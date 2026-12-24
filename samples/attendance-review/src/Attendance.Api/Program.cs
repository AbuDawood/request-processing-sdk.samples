using AttendanceSample;
using RequestProcessing.Core.RemoteCapability;
using Attendance.Api.Simulation;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;
using Attendance.Api.Movements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.Sqlite;

var project = Path.GetFullPath("../../..", AppContext.BaseDirectory);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = project });
var name = builder.Configuration["run"] ?? DemoTrust.DefaultRun;
if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"\A[a-zA-Z0-9_-]{1,40}\z"))
    throw new ArgumentException("Choose a simple run name.");
var setup = builder.Configuration.GetValue<bool>("setup");
var design = Microsoft.EntityFrameworkCore.EF.IsDesignTime;
var pair = builder.Configuration.GetValue<bool>("pair");
var verify = builder.Configuration["verify"];
var redeliver = builder.Configuration["redeliver"];
var serving = !setup && !design && !pair && verify == null && redeliver == null;
var location = Path.GetFullPath(Path.Combine(project, "../../.local/runs", name));
var root = design ? location : DemoTrust.Storage(location, setup);
var port = builder.Configuration.GetValue("port", 5180);
if (port is < 1024 or > 65532) throw new ArgumentOutOfRangeException(nameof(port));

if (builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
    throw new InvalidOperationException("Only the sample loopback ports are supported.");

builder.Logging.SetMinimumLevel(LogLevel.Warning);
string Store(string file) => new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, file + ".db") }.ToString();
builder.Services.AddDbContextFactory<AttendanceDbContext>(options => options.UseSqlite(Store("attendance")));
if (design)
{
    await using var modelHost = builder.Build();
    return;
}

using var lease = File.Open(Path.Combine(root, "attendance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
var manifest = Path.Combine(root, "ports");
if (setup && !File.Exists(manifest))
    File.WriteAllText(manifest, port.ToString());
if (!File.Exists(manifest) || File.ReadAllText(manifest) != port.ToString())
    throw new InvalidOperationException("Run setup first and use the original port pair for this run.");

// TODO-SDK-04 Keep each service ID unique within the attendance application.
var catalogue = builder.Services.AddRemoteCapability(DemoTrust.EnvironmentId, DemoTrust.Server, server =>
    server.AddApplication(DemoTrust.Application, application =>
    {
        application.AddService(DemoTrust.Referrals, ReferralSender.Declare);
        application.AddService(DemoTrust.Movements, MovementOperations.Declare);
    }));
using var remote = new DemoTrust(root, port, RemoteSide.Business, setup, catalogue.Digest);
remote.Configure(builder, port, pair || setup);
if (!setup && !pair && !remote.Trust.Active)
    throw new InvalidOperationException("No active sample enrollment. Check the private run.");

if (serving)
{
    builder.Host.UseWolverine(options =>
    {
        options.UseSqlitePersistenceAndTransport(Store("messages"));
        options.PublishMessage<Referral>().ToSqliteQueue("presence").UseDurableOutbox();
    });
}
var secretPath = Path.Combine(root, "peer.key");
if (setup && !File.Exists(secretPath)) File.WriteAllText(secretPath, Guid.NewGuid().ToString("N"));
var secret = File.ReadAllText(secretPath);
builder.Services.AddSingleton<Faults>();
if (serving)
{
    builder.Services.AddHostedService<ScenarioGenerator>();
    builder.Services.AddHostedService<ReferralPublisher>();
}
await using var app = builder.Build();
remote.Mount(app);
if (pair)
{
    await remote.AcceptAsync(app);
    return;
}

if (setup)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AttendanceDbContext>().Database.MigrateAsync();
    return;
}
if (redeliver != null)
{
    // With the running owner stopped, the run lock and this transaction fence the original set.
    var movement = Guid.Parse(redeliver);
    remote.Trust.Demand(remote.Publish);
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AttendanceDbContext>();
    await using var tx = await db.Database.BeginTransactionAsync();
    var originals = db.Publications.Where(p => p.MovementId == movement);
    if (!await db.Movements.AnyAsync(m => m.Id == movement && m.Status == "Pending") ||
        await originals.AnyAsync(p => p.Status != "Sent"))
        throw new InvalidOperationException("Only pending, previously sent movements are eligible.");
    var count = await originals.ExecuteUpdateAsync(set => set
        .SetProperty(p => p.Status, "Pending").SetProperty(p => p.Next, 0L));
    if (count == 0)
        throw new InvalidOperationException("The original referral is missing.");
    await tx.CommitAsync();
    Console.WriteLine($"Requeued {count} retained publication(s) without changing the movement.");
    return;
}
if (verify != null)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    if (verify != "rollback")
        throw new ArgumentException("Unknown sender check.");
    await ReferralSender.VerifyRollbackAsync(app.Services, timeout.Token);
    Console.WriteLine("PASS SQLite sender rollback and foreign transaction refusal");
    return;
}
app.MapGet("/health", () => new { name, port, host = "Attendance" });
// The simulator key grants access only to local controls. Business operations use private SDK routes.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/simulation") && context.Request.Headers["X-Run-Key"] != secret)
    {
        context.Response.StatusCode = 403;
        return;
    }
    await next();
});
app.MapGet("/simulation", (AttendanceDbContext db, Faults faults, Guid? run) =>
{
    var batch = db.SimulationRuns.OrderByDescending(x => x.Started).FirstOrDefault(x => !run.HasValue || x.Id == run);
    var cases = db.Movements.Where(m => batch != null && m.Run == batch.Id);
    return Results.Ok(new
    {
        batch,
        faults,
        ScenarioGenerator.Cases,
        pending = db.Movements.Count(m => m.Status == "Pending" || m.Status == "Detecting"),
        total = db.Movements.Count(),
        failed = db.Publications.Count(p => p.Status == "Failed"),
        rows = cases.OrderByDescending(m => m.Sequence).Take(1000).Select(m => new
        {
            m.Id,
            m.Run,
            m.Employee,
            m.Kind,
            m.Status,
            m.Expected,
            m.Scenario,
            m.Created,
            m.Completed,
            m.Notices,
            m.Effects,
            m.Detections,
            m.Correlation,
            m.Revision,
            dispatch = db.Publications.Where(p => p.MovementId == m.Id).OrderBy(p => p.Id)
                .Select(p => new { p.Status, p.Attempts }).FirstOrDefault()
        }).ToList()
    });
});
app.MapPost("/simulation", ScenarioGenerator.Start);
app.MapPost("/simulation/{command}", (string command, AttendanceDbContext db, Faults faults) =>
{
    switch (command)
    {
        case "offline":
            faults.Unavailable = true;
            break;
        case "online":
            faults.Unavailable = false;
            break;
        case "hold":
            faults.Hold = true;
            break;
        case "hold-updates":
            faults.HoldUpdates = true;
            break;
        case "release":
            faults.HoldUpdates = false;
            faults.Hold = false;
            break;
        case "break-send":
            faults.FailSend = true;
            break;
        case "restore-send":
            faults.FailSend = false;
            break;
        case "republish":
            db.Publications.Where(p => p.Status == "Failed").ExecuteUpdate(s =>
                s.SetProperty(p => p.Status, "Pending").SetProperty(p => p.Attempts, 0).SetProperty(p => p.Next, 0L));
            break;
        default:
            using (var tx = db.Database.BeginTransaction())
            {
                var run = db.SimulationRuns.SingleOrDefault(r => r.State == "Running" || r.State == "Paused");
                if (run is null || command is not ("pause" or "resume" or "stop"))
                    return Results.Conflict();
                run.State = command switch
                {
                    "pause" => "Paused",
                    "resume" => "Running",
                    _ => "Stopped"
                };
                db.SaveChanges();
                tx.Commit();
            }
            break;
    }
    return Results.Ok();
});
app.Run();
