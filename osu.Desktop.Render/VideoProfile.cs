using System;
using System.Collections.Generic;
using System.Globalization;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Maps the Quality / Codec / Encoder settings to ffmpeg encoder arguments (output side only).
    /// The numbers were chosen by measuring 30 s of a 1080p60 render against a lossless reference (VMAF, see README):
    /// libx264 and libx265 use constant quality (CRF), the VideoToolbox encoders use their constant-quality mode (-q:v).
    /// </summary>
    public static class VideoProfile
    {
        public const string Compact = "Compact";
        public const string Balanced = "Balanced";
        public const string High = "High";
        public const string Custom = "Custom";

        public static bool IsHevc(RenderOptions o) => o.Effective["Codec"] == "HEVC";

        public static bool IsHardware(RenderOptions o) => o.Effective["Encoder"].Contains("videotoolbox", StringComparison.OrdinalIgnoreCase);

        /// <summary>The ffmpeg encoder name: the Codec setting picks the family (H.264 / HEVC), the Encoder setting software or hardware.</summary>
        public static string EncoderName(RenderOptions o) => (IsHevc(o), IsHardware(o)) switch
        {
            (false, false) => "libx264",
            (false, true) => "h264_videotoolbox",
            (true, false) => "libx265",
            (true, true) => "hevc_videotoolbox",
        };

        private static string s(int v) => v.ToString(CultureInfo.InvariantCulture);

        /// <summary>Encoder arguments for the video stream: codec, rate control, GOP and the HEVC tag.</summary>
        public static List<string> Args(RenderOptions o)
        {
            string quality = o.Effective["Quality"];
            bool hevc = IsHevc(o);
            var a = new List<string>();
            string gop = s(o.Fps * 4);

            if (IsHardware(o))
            {
                a.AddRange(new[] { "-c:v", EncoderName(o), "-g", gop, "-allow_sw", "1" });

                if (quality == Custom)
                {
                    // bitrate mode, scaled with the pixel rate (16 Mbit/s for 1080p60 H.264; HEVC needs ~60% of it).
                    double rate = o.Width * (double)o.Height * o.Fps / (1920.0 * 1080 * 60);
                    double mbit = Math.Max(4, Math.Round(16 * rate * (hevc ? 0.6 : 1)));
                    a.AddRange(new[] { "-b:v", $"{mbit.ToString(CultureInfo.InvariantCulture)}M" });
                }
                else
                {
                    // constant quality: the bitrate follows resolution, fps and content by itself.
                    int q = (quality, hevc) switch
                    {
                        (Compact, false) => 55,
                        (Compact, true) => 56,
                        (High, false) => 72,
                        (High, true) => 74,
                        (_, false) => 64,
                        _ => 63,
                    };
                    a.AddRange(new[] { "-q:v", s(q) });
                }
            }
            else if (hevc)
            {
                // open-gop=0: every keyframe is an IDR, so the stream can be cut / spliced at keyframes (vertical fade-out).
                int crf = quality switch { Compact => 25, High => 12, Custom => o.Crf, _ => 21 };
                a.AddRange(new[] { "-c:v", "libx265", "-preset", o.Preset ?? "medium", "-crf", s(crf), "-x265-params", "aq-mode=3:open-gop=0:log-level=error", "-g", gop });
            }
            else if (quality == Custom)
                a.AddRange(new[] { "-c:v", "libx264", "-preset", o.Preset ?? "fast", "-crf", s(o.Crf), "-g", gop });
            else
            {
                // -tune animation + aq-mode 3 (more bits for dark areas) suit flat dark game footage: better VMAF per bit than the default tune.
                int crf = quality switch { Compact => 23, High => 12, _ => 19 };
                a.AddRange(new[] { "-c:v", "libx264", "-preset", o.Preset ?? "fast", "-tune", "animation", "-x264-params", "aq-mode=3", "-crf", s(crf), "-g", gop });
            }

            // QuickTime / Finder / iOS only play HEVC tagged hvc1
            if (hevc) a.AddRange(new[] { "-tag:v", "hvc1" });

            return a;
        }
    }
}
