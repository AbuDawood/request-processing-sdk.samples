using System.Text.Json;
using System.Text.Json.Nodes;
using AttendanceSample;
using RequestProcessing.Core.RemoteCapability;
using Review.Api.Timing;
using Review.Api.Diagnostics;
using Review.Api.Infrastructure.Persistance.InboxDbContext;
using Review.Api.Requests;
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
var verify = builder.Configuration["verify"];
var serving = !setup && !design && verify == null;
var location = Path.GetFullPath(Path.Combine(project, "../../.local/runs", name));
var root = design ? location : DemoTrust.Storage(location, setup);
var port = builder.Configuration.GetValue("port", 5180);
if (port is < 1024 or > 65532) throw new ArgumentOutOfRangeException(nameof(port));
var attendance = $"http://127.0.0.1:{port}";
var inbox = $"http://127.0.0.1:{port + 1}";
if (builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
    throw new InvalidOperationException("Only the sample loopback ports are supported.");

builder.Logging.SetMinimumLevel(LogLevel.Warning);
string Store(string file) => new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, file + ".db") }.ToString();
builder.Services.AddDbContextFactory<InboxDbContext>(options => options.UseSqlite(Store("inbox")));
if (design)
{
    await using var modelHost = builder.Build();
    return;
}

using var lease = File.Open(Path.Combine(root, "inbox.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
var manifest = Path.Combine(root, "ports");
if (setup && !File.Exists(manifest))
    File.WriteAllText(manifest, port.ToString());
if (!File.Exists(manifest) || File.ReadAllText(manifest) != port.ToString())
    throw new InvalidOperationException("Run setup first and use the original port pair for this run.");

using var remote = new DemoTrust(root, port, RemoteSide.Workflow, setup);
remote.Configure(builder, port, setup);
if (!setup && !remote.Trust.Active)
    throw new InvalidOperationException("No active sample enrollment. Check the private run.");
builder.Services.AddSingleton<AttendanceClient>();

if (serving)
{
    builder.Host.UseWolverine(options =>
    {
        options.UseSqlitePersistenceAndTransport(Store("messages"));
        options.ListenToSqliteQueue("presence").UseDurableInbox().Sequential();
    });
}
var secretPath = Path.Combine(root, "peer.key");
if (setup && !File.Exists(secretPath)) File.WriteAllText(secretPath, Guid.NewGuid().ToString("N"));
var secret = File.ReadAllText(secretPath);
builder.Services.AddSingleton<WorkflowRules>();
builder.Services.AddSingleton<ReviewClock>();
builder.Services.AddHttpClient("owner", client =>
{
    client.BaseAddress = new Uri(attendance);
    client.Timeout = TimeSpan.FromMilliseconds(1600);
    client.DefaultRequestHeaders.Add("X-Run-Key", secret);
});
builder.Services.AddHttpClient("board", client => client.BaseAddress = new Uri(inbox));
builder.Services.AddSingleton<ReviewService>();
if (serving) builder.Services.AddHostedService<ReviewWorker>();
await using var app = builder.Build();
remote.Mount(app);

if (setup)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<InboxDbContext>().Database.MigrateAsync();
    await remote.EnrollAsync(app, project, name, port);
    return;
}
if (verify != null)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    if (verify == "revoke")
    {
        if (!name.StartsWith("test-", StringComparison.Ordinal))
            throw new InvalidOperationException("Use a separate test run.");
        remote.Trust.DisableApplication(DemoTrust.Application, "inbox");
        try
        {
            await app.Services.GetRequiredService<RemoteClient>().DiscoverAsync(DemoTrust.Application, timeout.Token);
            throw new InvalidOperationException("Revoked discovery unexpectedly succeeded.");
        }
        catch (Exception error) when (error is RemoteTrustException or RemoteFailure { Error: RemoteError.Forbidden })
        {
            Console.WriteLine("PASS revoked application refused");
        }
    }
    else
    {
        await app.Services.GetRequiredService<AttendanceClient>().ProveAsync(Guid.Parse(verify), timeout.Token);
        Console.WriteLine("PASS replay, conflict and owner receipt");
    }
    return;
}
app.MapGet("/health", () => new { name, port, host = "Review" });
app.Services.GetRequiredService<WorkflowRules>();
app.UseDefaultFiles();
app.UseStaticFiles();
string Actor(HttpContext context) => context.Request.Headers["X-Admin-Id"].ToString();
bool Operator(string actor) => actor is "admin" or "admin2";
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !Reviewers.People.ContainsKey(Actor(context)))
    {
        context.Response.StatusCode = 403;
        return;
    }
    await next();
});
app.MapGet("/api/actors", () => Reviewers.People.Select(p => new { id = p.Key, p.Value.Role, p.Value.Office }));
app.MapGet("/api/requests", (HttpContext context, InboxDbContext db, string? status, string? operation,
    string? search, Guid? run, int? page) =>
{
    var actor = Actor(context);
    var rows = Reviewers.Visible(db.ReviewRequests.AsNoTracking(), actor);
    if (run.HasValue)
        rows = rows.Where(r => r.Run == run);
    if (!string.IsNullOrEmpty(status))
        rows = rows.Where(r => r.Status == status);
    if (!string.IsNullOrEmpty(operation))
        rows = rows.Where(r => r.Operation == operation);
    if (!string.IsNullOrWhiteSpace(search))
        rows = rows.Where(r => r.Employee.Contains(search) || r.Correlation.ToString().ToLower().Contains(search.ToLower()));
    return new
    {
        total = rows.Count(),
        pending = rows.Count(r => r.Closed == null),
        approved = rows.Count(r => r.Status == "Approved"),
        rejected = rows.Count(r => r.Status == "Rejected"),
        failed = rows.Count(r => r.Operation == "Failed"),
        rows = rows.OrderByDescending(r => r.Received).ThenBy(r => r.Id).Skip(Math.Clamp(page ?? 0, 0, 100000) * 40).Take(40)
            .Select(r => new
            {
                r.Id,
                r.Employee,
                r.Status,
                r.Operation,
                r.Manager,
                r.Kind,
                r.Attempts,
                r.Scenario,
                r.Version,
                r.Received,
                r.Late,
                r.Revision,
                r.Correlation,
                r.Run,
                r.Cycle,
                r.RetryAt
            }).ToList()
    };
});
app.MapGet("/api/requests/{id:guid}", async (Guid id, HttpContext context, InboxDbContext db, AttendanceClient client) =>
{
    var actor = Actor(context);
    var r = Reviewers.Visible(db.ReviewRequests, actor).SingleOrDefault(r => r.Id == id);
    if (r is null)
        return Results.NotFound();
    var assigned = Reviewers.Assigned(r, actor);
    var evidence = r.Body == null ? null : JsonSerializer.Deserialize<DecisionReservation>(r.Body);
    JsonNode? movement = null;
    if (assigned || Operator(actor))
    {
        movement = await client.ObserveAsync(id, Operator(actor), context.RequestAborted);
    }
    return Results.Ok(new
    {
        r.Id,
        r.Workflow,
        r.Message,
        r.Run,
        r.Correlation,
        r.Employee,
        r.Organization,
        r.Kind,
        r.Status,
        r.Manager,
        r.Operation,
        r.OperationId,
        r.DecisionKey,
        r.Attempts,
        r.Checks,
        r.RetryAt,
        r.Version,
        r.Digest,
        r.Cycle,
        r.Revision,
        r.OwnerRevision,
        r.Late,
        r.Received,
        r.Reminder,
        r.Deadline,
        r.Closed,
        r.Scenario,
        r.Mode,
        binding = evidence == null ? null : new
        {
            evidence.Pin.Caller.Operation,
            evidence.Pin.Caller.Application,
            evidence.Pin.Caller.ServiceId,
            evidence.Pin.Caller.Version,
            evidence.Pin.Revision,
            Attempt = evidence.Call.AttemptId
        },
        canAct = assigned && r.Operation == "Pending",
        canRetry = assigned && r.Operation == "Failed",
        movement,
        receipt = r.ReceiptJson is null ? null : JsonSerializer.Deserialize<Receipt>(r.ReceiptJson),
        history = db.History.Where(c => c.RequestId == id).OrderBy(c => c.Id).ToList(),
        notices = db.Notices.Where(n => n.RequestId == id).OrderBy(n => n.Id).ToList()
    });
});
app.MapPost("/api/requests/{id:guid}/action", (Guid id, Choice choice, HttpContext context, ReviewService service)
    => service.Act(id, Actor(context), choice));
app.MapPost("/api/requests/{id:guid}/retry", (Guid id, HttpContext context, ReviewService service)
    => service.Recover(id, Actor(context)));
app.MapGet("/api/notices", (HttpContext context, InboxDbContext db) =>
{
    var actor = Actor(context);
    var isOperator = Operator(actor);
    var visible = Reviewers.Visible(db.ReviewRequests, actor);
    return (from n in db.Notices
            join r in visible on n.RequestId equals r.Id
            where n.Recipient == actor || isOperator
            orderby n.Id descending
            select new
            {
                r.Employee,
                n.RequestId,
                n.Recipient,
                n.Cycle,
                n.Attempts,
                n.Status,
                n.Next
            }).Take(100).ToList();
});
app.MapGet("/api/metrics", (HttpContext context, InboxDbContext db) =>
    !Operator(Actor(context)) ? Results.StatusCode(403) : Results.Ok(new
    {
        timings = Measurements.Snapshot(),
        duplicates = db.History.Count(c => c.Event == "Duplicate"),
        conflicts = db.History.Count(c => c.Event == "Conflict"),
        failures = db.ReviewRequests.Count(r => r.Operation == "Failed"),
        retries = db.ReviewRequests.Count(r => r.Attempts > 1)
    }));
app.MapMethods("/api/simulation/{command?}", ["GET", "POST"], async (string? command, HttpContext context,
    IHttpClientFactory clients, ReviewClock clock, InboxDbContext db) =>
{
    if (!Operator(Actor(context)))
        return Results.StatusCode(403);
    var post = HttpMethods.IsPost(context.Request.Method);
    if (post && command is "pause-intake" or "resume-intake")
    {
        clock.Paused = command == "pause-intake";
        return Results.Ok();
    }
    if (command is not null && !new[] { "offline", "online", "hold", "release", "restore-send", "break-send",
        "pause", "resume", "stop", "republish" }.Contains(command))
        return Results.BadRequest();
    using var http = clients.CreateClient("owner");
    try
    {
        if (post)
        {
            using var response = command is null
                ? await http.PostAsJsonAsync("/simulation", await context.Request.ReadFromJsonAsync<JsonNode>())
                : await http.PostAsync("/simulation/" + command, null);
            return Results.Content(await response.Content.ReadAsStringAsync(), "application/json", statusCode: (int)response.StatusCode);
        }
        var data = (await http.GetFromJsonAsync<JsonObject>("/simulation" + context.Request.QueryString))!;
        data["pausedIntake"] = clock.Paused;
        data["interval"] = clock.Interval;
        data["deadline"] = clock.Deadline;
        if (data["batch"] is JsonObject batch)
        {
            var run = batch["id"]!.GetValue<Guid>();
            var seen = db.ReviewRequests.AsNoTracking().Where(r => r.Run == run)
                .Select(r => new { r.Id, r.Status, r.Operation, r.Correlation, r.Closed }).ToDictionary(r => r.Id);
            foreach (var row in data["rows"]!.AsArray())
            {
                var m = row!.AsObject();
                var referred = m["dispatch"] is not null;
                var found = seen.TryGetValue(m["id"]!.GetValue<Guid>(), out var r);
                var effects = m["effects"]!.GetValue<int>();
                var notices = m["notices"]!.GetValue<int>();
                var expected = m["expected"]!.GetValue<string>();
                var status = m["status"]!.GetValue<string>();
                var bad = effects > 1 || notices != effects || found && r!.Correlation != m["correlation"]!.GetValue<Guid>()
                    || !referred && (found || effects != 0)
                    || r?.Closed != null && (r.Status != status || effects != 1)
                    || m["dispatch"]?["status"]?.ToString() == "Failed" || r?.Operation == "Failed" && expected != "Pending";
                m["request"] = r?.Status;
                m["operation"] = r?.Operation;
                m["verdict"] = bad ? "Failed" :
                    status == "Detecting" || (referred && !found) || (effects == 1 && r?.Closed is null) ? "Running" :
                    status == "Pending" ? "Waiting" : expected == status ? "Passed" : "Failed";
            }
        }
        return Results.Json(data);
    }
    catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
    {
        return Results.StatusCode(503);
    }
});
app.Run();
