using Microsoft.EntityFrameworkCore;
using Review.Api.Infrastructure.Persistance.InboxDbContext;
using Review.Api.Requests;
using static Review.Api.Requests.ReferralHandler;
using static Review.Api.Requests.ReviewClock;

namespace Review.Api.Timing;

/// <summary>Drives persisted deadlines, local notices and optional simulated reviewers.</summary>
/// <param name="factory">Short-lived Inbox connections.</param>
/// <param name="clock">Reminder interval and intake switch.</param>
/// <param name="rules">Pinned workflow plans.</param>
/// <param name="service">Receipt reconciliation.</param>
/// <param name="clients">Loopback client using the same routes as the board.</param>
/// <param name="logger">Records a deferred tick.</param>
internal sealed class ReviewWorker(IDbContextFactory<InboxDbContext> factory, ReviewClock clock,
    WorkflowRules rules, ReviewService service, IHttpClientFactory clients, ILogger<ReviewWorker> logger) : BackgroundService
{
    /// <summary>Resumes due work after every restart.</summary>
    /// <param name="stoppingToken">Host cancellation.</param>
    /// <returns>Completion at shutdown.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                Timers();
                Notices();
                using var db = factory.CreateDbContext();
                var now = Now;
                var checks = db.ReviewRequests.Where(r => r.RetryAt <= now).OrderBy(r => r.RetryAt).Take(25).Select(r => r.Id).ToList();
                foreach (var id in checks)
                    await service.Recover(id);
                var actions = db.ReviewRequests.AsNoTracking().Where(r => r.AutoAt <= now && r.Operation == "Pending")
                    .OrderBy(r => r.AutoAt).Take(25).ToList();
                await Parallel.ForEachAsync(actions, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stoppingToken },
                    async (r, token) =>
                    {
                        var actor = r.Status == "PendingAdminApproval" ? "admin" : r.Manager!;
                        if (r.Scenario == "concurrency")
                            await Task.WhenAll(Submit(r, actor, token), Submit(r, "admin2", token));
                        else
                            await Submit(r, actor, token);
                    });
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Review tick deferred");
            }
        }
    }

    private async Task Submit(ReviewRequest r, string actor, CancellationToken token)
    {
        using var client = clients.CreateClient("board");
        client.DefaultRequestHeaders.Add("X-Admin-Id", actor);
        var choice = r.Scenario == "rejected" ? new Choice(r.Revision, "reject", "Synthetic rejection")
            : new Choice(r.Revision, "approve", null);
        using var result = await client.PostAsJsonAsync($"/api/requests/{r.Id}/action", choice, token);
    }

    private void Timers()
    {
        using var db = factory.CreateDbContext();
        var now = Now;
        var due = db.ReviewRequests.Where(r => r.Status == "PendingManagerApproval" && r.Operation == "Pending" &&
            (r.Reminder <= now || r.Deadline <= now));
        if (!due.Any())
            return;
        using var tx = db.Database.BeginTransaction();
        foreach (var r in due.OrderBy(x => x.Deadline).Take(100).ToList())
        {
            if (r.Deadline <= now)
            {
                var decision = rules.Evaluate(r, "escalate");
                if (decision.State != "PendingAdminApproval")
                    continue;
                r.Status = decision.State;
                r.Late = true;
                r.Revision++;
                r.Reminder = r.Deadline = null;
                Notify(db, r, "admins", 0);
                Record(db, r, "escalate", r.Workflow);
            }
            else
            {
                // Skip missed intervals on downtime instead of delivering a burst.
                r.Cycle += 1 + (int)((now - r.Reminder!.Value) / clock.Interval);
                r.Reminder += (1 + (now - r.Reminder.Value) / clock.Interval) * clock.Interval;
                Notify(db, r, r.Manager!, r.Cycle);
                Record(db, r, $"Reminder {r.Cycle}", r.Workflow);
            }
        }
        db.SaveChanges();
        tx.Commit();
    }

    private void Notices()
    {
        using var db = factory.CreateDbContext();
        var now = Now;
        var due = db.Notices.Where(n => n.Next <= now && (n.Status == "Pending" || n.Status == "WaitingRetry"));
        if (!due.Any())
            return;
        using var tx = db.Database.BeginTransaction();
        foreach (var n in due.OrderBy(x => x.Id).Take(100).ToList())
        {
            var r = db.ReviewRequests.Find(n.RequestId)!;
            if (r.Operation != "Pending" || (r.Late && n.Recipient != "admins"))
                n.Status = "Suppressed";
            else if (++n.Attempts == 1 && r.Scenario == "notification-failure")
            {
                n.Status = "WaitingRetry";
                n.Next = now + 5000;
            }
            else
                n.Status = "Delivered";
            Record(db, r, $"Notice {n.Cycle} {n.Status}", r.Workflow);
        }
        db.SaveChanges();
        tx.Commit();
    }
}
