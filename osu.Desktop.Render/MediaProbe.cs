using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace osu.Desktop.Render
{
    public static class MediaProbe
    {
        /// <summary>Duration of a media file in seconds (via ffprobe next to ffmpeg), or null when unknown.</summary>
        public static double? Duration(string ffmpegPath, string file)
        {
            string? dir = Path.GetDirectoryName(ffmpegPath);
            string probe = dir != null && File.Exists(Path.Combine(dir, "ffprobe")) ? Path.Combine(dir, "ffprobe") : "ffprobe";

            try
            {
                var psi = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (string a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                string text = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return p.ExitCode == 0 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 ? d : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Presentation times (s) of the keyframes of the first video stream (empty when unknown).</summary>
        public static List<double> KeyframeTimes(string ffmpegPath, string file)
        {
            var result = new List<double>();
            string? dir = Path.GetDirectoryName(ffmpegPath);
            string probe = dir != null && File.Exists(Path.Combine(dir, "ffprobe")) ? Path.Combine(dir, "ffprobe") : "ffprobe";

            try
            {
                var psi = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (string a in new[] { "-v", "error", "-select_streams", "v:0", "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", file })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                string text = p.StandardOutput.ReadToEnd();
                p.WaitForExit();

                foreach (string line in text.Split('\n', System.StringSplitOptions.RemoveEmptyEntries))
                {
                    if (double.TryParse(line.Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                        result.Add(d);
                }
            }
            catch
            {
            }

            return result;
        }
    }
}
