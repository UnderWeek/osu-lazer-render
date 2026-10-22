using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Opt-in per-stage timing (set OSU_RENDER_PROFILE=1). Stages are accumulated and printed as ms/frame when the render ends.
    /// </summary>
    public static class Profiler
    {
        public static readonly bool Enabled = Environment.GetEnvironmentVariable("OSU_RENDER_PROFILE") == "1";

        private static readonly Dictionary<string, (long ticks, long count)> stages = new Dictionary<string, (long, long)>();
        private static readonly object gate = new object();

        public readonly struct Scope : IDisposable
        {
            private readonly string? name;
            private readonly long start;

            public Scope(string name)
            {
                this.name = name;
                start = Stopwatch.GetTimestamp();
            }

            public void Dispose()
            {
                if (name == null) return;

                long t = Stopwatch.GetTimestamp() - start;

                lock (gate)
                {
                    stages.TryGetValue(name, out var s);
                    stages[name] = (s.ticks + t, s.count + 1);
                }
            }
        }

        private static TimeSpan cpuAtReset;

        public static void Reset()
        {
            lock (gate) stages.Clear();
            if (Enabled) cpuAtReset = Process.GetCurrentProcess().TotalProcessorTime;
        }

        public static Scope Measure(string name) => Enabled ? new Scope(name) : default;

        public static void Report(long frames)
        {
            if (!Enabled || frames <= 0) return;

            lock (gate)
            {
                Console.WriteLine("Profile (ms per captured frame; avg per call in brackets):");
                Console.WriteLine($"  process cpu (all threads, excl. ffmpeg) {(Process.GetCurrentProcess().TotalProcessorTime - cpuAtReset).TotalMilliseconds / frames:F2} ms/frame");

                foreach (var kv in stages.OrderBy(k => k.Key))
                {
                    double total = kv.Value.ticks * 1000.0 / Stopwatch.Frequency;
                    Console.WriteLine($"  {kv.Key,-18} {total / frames,7:F2} ms/frame   [{total / kv.Value.count:F2} ms x {kv.Value.count}]");
                }
            }
        }
    }
}
