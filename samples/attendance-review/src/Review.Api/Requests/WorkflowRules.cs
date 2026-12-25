using System.Diagnostics;
using Review.Api.Diagnostics;
using RequestProcessing.Core.Workflow.Decisions;
using RequestProcessing.Core.Workflow.Definitions;

namespace Review.Api.Requests;

/// <summary>Compiles the two immutable, service-free plans and evaluates individual signals.</summary>
public sealed class WorkflowRules
{
    private readonly Dictionary<int, WorkflowPlan> plans = new();

    /// <summary>Fails startup if either supplied release cannot be compiled.</summary>
    public WorkflowRules()
    {
        foreach (var version in new[] { 1, 2 })
        {
            var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, $"review-{version}.yaml"));
            var start = Stopwatch.GetTimestamp();
            // TODO-SDK-06 Compile each release once and keep its digest for later decisions.
            var result = new WorkflowCompiler().Compile(yaml, "yaml");
            Measurements.Add("SDK compile", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (result.Plan?.ReleaseVersion != version)
                throw new InvalidDataException($"Invalid release {version} {string.Join(", ", result.Diagnostics)}");
            plans.Add(version, result.Plan);
        }
    }

    /// <summary>Resolves the exact release digest at admission.</summary>
    /// <param name="version">Chosen version.</param>
    /// <returns>Canonical digest for future pin checks.</returns>
    internal string Digest(int version) => plans[version].Digest;

    /// <summary>Evaluates a signal against the stored version and state without committing an effect.</summary>
    /// <param name="request">Persisted workflow facts.</param>
    /// <param name="signal">Named event to evaluate.</param>
    /// <returns>The SDK decision including refused transitions.</returns>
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
}
