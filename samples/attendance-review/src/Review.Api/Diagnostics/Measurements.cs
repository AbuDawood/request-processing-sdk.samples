using System.Collections.Concurrent;
using System.Diagnostics;

namespace Review.Api.Diagnostics;

/// <summary>Separates bounded in-process timing samples from persistent business evidence.</summary>
internal static class Measurements
{
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<double>> Samples = new();

    /// <summary>Records milliseconds for one named observation.</summary>
    /// <param name="name">Measured operation.</param>
    /// <param name="milliseconds">Elapsed time in milliseconds.</param>
    internal static void Add(string name, double milliseconds)
    {
        var series = Samples.GetOrAdd(name, _ => new());
        series.Enqueue(milliseconds);
        if (series.Count > 10000)
            series.TryDequeue(out _);
    }

    /// <summary>Summarizes recent observations using nearest ranks.</summary>
    /// <returns>Per-stage sample counts, percentiles and process observations.</returns>
    internal static object Snapshot()
    {
        using var process = Process.GetCurrentProcess();
        return new
        {
            process.WorkingSet64,
            CpuSeconds = process.TotalProcessorTime.TotalSeconds,
            Stages = Samples.Select(pair =>
            {
                var values = pair.Value.ToArray();
                Array.Sort(values);
                double Rank(double p) => values.Length == 0 ? 0 : values[(int)Math.Ceiling(values.Length * p) - 1];
                return new
                {
                    Stage = pair.Key,
                    Count = values.Length,
                    P50 = Rank(.5),
                    P95 = Rank(.95),
                    P99 = Rank(.99)
                };
            }).ToArray()
        };
    }
}
