using System.Text.Json;
using Attendance.Api.Infrastructure.Persistance.AttendanceDbContext;
using Attendance.Api.Movements;
using Microsoft.EntityFrameworkCore;
using static Attendance.Api.Movements.MovementService;

namespace Attendance.Api.Simulation;

/// <summary>Persists reproducible generator settings and the next sequence across restarts.</summary>
public sealed class SimulationRun
{
    /// <summary>Batch identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Seed for deterministic scenario selection.</summary>
    public int Seed
    {
        get; set;
    }
    /// <summary>Zero runs continuously.</summary>
    public int Limit
    {
        get; set;
    }
    /// <summary>Cases already committed.</summary>
    public int Generated
    {
        get; set;
    }
    /// <summary>Maximum cases per second.</summary>
    public int Rate
    {
        get; set;
    }
    /// <summary>Maximum outstanding movements.</summary>
    public int Cap
    {
        get; set;
    }
    /// <summary>Reviewer delay in milliseconds.</summary>
    public int Delay
    {
        get; set;
    }
    /// <summary>Manual, automatic or mixed.</summary>
    public string Mode { get; set; } = "";
    /// <summary>Weighted case choices as JSON.</summary>
    public string Weights { get; set; } = "";
    /// <summary>Workflow release to request.</summary>
    public int Version
    {
        get; set;
    }
    /// <summary>Current run control.</summary>
    public string State { get; set; } = "Running";
    /// <summary>Start time in UTC milliseconds.</summary>
    public long Started
    {
        get; set;
    }
    /// <summary>Earliest next generation time.</summary>
    public long Next
    {
        get; set;
    }
}

/// <summary>Temporary owner outages apply to both the board and automated callers.</summary>
internal sealed class Faults
{
    /// <summary>Simulate an offline Attendance REST interface.</summary>
    public bool Unavailable
    {
        get; set;
    }
    /// <summary>Hold committed referrals before sending.</summary>
    public bool Hold
    {
        get; set;
    }
    /// <summary>Keep owner updates pending while delivering the first referral.</summary>
    public volatile bool HoldUpdates;
    /// <summary>Simulate persistent transport errors.</summary>
    public bool FailSend
    {
        get; set;
    }
}

/// <summary>Controls the bounded local generator.</summary>
/// <param name="Limit">Case count or zero for continuous generation.</param>
/// <param name="Seed">Repeatable choice seed.</param>
/// <param name="Rate">Cases per second.</param>
/// <param name="Cap">Maximum outstanding movements.</param>
/// <param name="Delay">Reviewer delay in milliseconds.</param>
/// <param name="Mode">Reviewer strategy.</param>
/// <param name="Version">Workflow release.</param>
/// <param name="Weights">Positive relative frequencies.</param>
public sealed record Batch(
    int Limit,
    int Seed,
    int Rate,
    int Cap,
    int Delay,
    string Mode,
    int Version,
    Dictionary<string, int> Weights);

/// <summary>Generates deterministic batches without a browser connection.</summary>
/// <param name="scopes">Keeps each tick and its enrolled publisher on one scoped owner context.</param>
/// <param name="logger">Records transient local failures.</param>
internal sealed class ScenarioGenerator(IServiceScopeFactory scopes, ILogger<ScenarioGenerator> logger) : BackgroundService
{
    /// <summary>Supported case names, including targeted transport and reviewer faults.</summary>
    internal static readonly string[] Cases = ["normal", "recorded-only", "detection-failure", "approved", "rejected",
        "no-manager", "manager-added", "escalation", "reminders", "delay", "failure", "retry", "duplicate",
        "lost-response", "concurrency", "stale", "notification-failure", "conflict", "self", "unknown", "send-retry"];

    /// <summary>Registers a validated run without displacing an existing producer.</summary>
    /// <param name="batch">Generator configuration.</param>
    /// <param name="db">Owner store.</param>
    /// <returns>New run or validation error.</returns>
    internal static IResult Start(Batch batch, AttendanceDbContext db)
    {
        if (batch.Limit is < 0 or > 1000 || batch.Rate is < 1 or > 100 || batch.Cap is < 1 or > 2000 ||
            batch.Mode is not ("manual" or "automatic" or "mixed") || batch.Delay is < 0 or > 60000 ||
            batch.Version is not (1 or 2) || batch.Weights is not { Count: > 0 } ||
            batch.Weights.Any(p => !Cases.Contains(p.Key) || p.Value is < 1 or > 1000))
            return Results.BadRequest("Check batch, rate, workflow and scenario weights.");
        using var tx = db.Database.BeginTransaction();
        if (db.SimulationRuns.Any(r => r.State == "Running" || r.State == "Paused"))
            return Results.Conflict("Stop the current run first.");
        var run = new SimulationRun
        {
            Seed = batch.Seed,
            Rate = batch.Rate,
            Limit = batch.Limit,
            Cap = batch.Cap,
            Mode = batch.Mode,
            Delay = batch.Delay,
            Started = Now,
            Next = Now,
            Version = batch.Version,
            Weights = JsonSerializer.Serialize(batch.Weights)
        };
        db.Add(run);
        db.SaveChanges();
        tx.Commit();
        return Results.Ok(run);
    }

    /// <summary>Ticks until shutdown and resumes persisted work on restart.</summary>
    /// <param name="stoppingToken">Application lifetime.</param>
    /// <returns>Completion at shutdown.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception error) { logger.LogError(error, "Generator tick deferred"); }
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AttendanceDbContext>();
        var now = Now;
        if (!db.SimulationRuns.Any(r => r.State == "Running" && r.Next <= now) && !db.Movements.Any(m => m.DetectAt <= now))
            return;
        using var tx = db.Database.BeginTransaction();
        Detect(db);
        var run = db.SimulationRuns.SingleOrDefault(r => r.State == "Running" && r.Next <= now);
        if (run is not null)
        {
            var free = run.Cap - db.Movements.Count(m => m.Status == "Pending" || m.Status == "Detecting");
            var sequence = db.Movements.Max(m => (long?)m.Sequence) ?? 0;
            var weights = JsonSerializer.Deserialize<Dictionary<string, int>>(run.Weights)!;
            var count = Math.Min(free, Math.Max(1, run.Rate / 10));
            for (var i = 0; i < count; i++)
            {
                var roll = new Random(unchecked(run.Seed + 7919 * run.Generated)).Next(weights.Values.Sum());
                var scenario = weights.First(p => (roll -= p.Value) < 0).Key;
                await CreateAsync(db, run, scenario, ++sequence,
                    referral => ReferralSender.QueueAsync(scope.ServiceProvider, referral, token));
                if (++run.Generated == run.Limit)
                {
                    run.State = "Completed";
                    break;
                }
            }
            run.Next = now + Math.Max(100, 1000 * count / run.Rate);
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }
}
