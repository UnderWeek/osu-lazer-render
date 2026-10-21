using System;
using System.Linq;
using System.Reflection;
using osu.Framework.Timing;
using osu.Game.Beatmaps;

namespace osu.Desktop.Render
{
    /// <summary>
    /// <see cref="InterpolatingFramedClock"/> (used by every <see cref="FramedBeatmapClock"/>) smooths time using a hard-coded real-time stopwatch.
    /// That would make gameplay time wobble depending on how fast frames are rendered, so the stopwatch is swapped for the deterministic frame clock.
    /// </summary>
    public static class ClockPatcher
    {
        private const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Patch(FramedBeatmapClock clock, IClock deterministic)
        {
            var interpolating = typeof(FramedBeatmapClock).GetFields(all).FirstOrDefault(f => f.FieldType == typeof(InterpolatingFramedClock))?.GetValue(clock) as InterpolatingFramedClock
                                ?? throw new InvalidOperationException("Could not find the interpolating clock of FramedBeatmapClock.");

            var field = typeof(InterpolatingFramedClock).GetField("realtimeClock", all)
                        ?? throw new InvalidOperationException("Could not find InterpolatingFramedClock.realtimeClock.");

            field.SetValue(interpolating, new FramedClock(deterministic));
        }

        /// <summary>Find the <see cref="FramedBeatmapClock"/> stored in any field of the given object (searching base types).</summary>
        public static FramedBeatmapClock? FindClock(object owner)
        {
            for (var t = owner.GetType(); t != null; t = t.BaseType)
            {
                foreach (var f in t.GetFields(all | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType == typeof(FramedBeatmapClock))
                        return f.GetValue(owner) as FramedBeatmapClock;
                }
            }

            return null;
        }
    }
}
