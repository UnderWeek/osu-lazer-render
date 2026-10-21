using System;
using System.Collections.Generic;

namespace osu.Desktop.Render
{
    /// <summary>A hit sound that was triggered during gameplay.</summary>
    public record HitsoundEvent(long VideoFrame, IReadOnlyList<(string Key, int Volume)> Samples, double? Balance);

    /// <summary>The audio source of a resolved hit sample: either a file on disk or raw file bytes (from embedded resources).</summary>
    public record SampleSource(string? Path, byte[]? Data, string Extension);

    /// <summary>
    /// Everything the game side hands back to <see cref="Program"/> once rendering has finished.
    /// </summary>
    public class RenderSession
    {
        public Exception? Error;

        /// <summary>Whether a video was successfully produced.</summary>
        public bool Completed;

        /// <summary>Hit sounds in gameplay time (ms of the beatmap timeline).</summary>
        public readonly List<HitsoundEvent> Hitsounds = new List<HitsoundEvent>();

        /// <summary>For every video frame (index) the position of the (silent) beatmap track in ms, and whether it was running.</summary>
        public readonly List<double> FrameTrackTimes = new List<double>();
        public readonly List<bool> FrameTrackRunning = new List<bool>();

        /// <summary>Resolved hit samples by key (null: not found anywhere).</summary>
        public readonly Dictionary<string, SampleSource?> Samples = new Dictionary<string, SampleSource?>();

        public double MasterVolume = 1;
        public double MusicVolume = 1;
        public double EffectVolume = 1;
        public double HitsoundVolume = 0.6;
        public double PositionalLevel = 0.2;

        /// <summary>Absolute path of the beatmap audio file inside the renderer storage.</summary>
        public string? AudioFilePath;

        public bool PitchAdjusted;

        public string? VideoOnlyPath;

        public Dictionary<string, string> BeatmapFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> SkinFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    }
}
