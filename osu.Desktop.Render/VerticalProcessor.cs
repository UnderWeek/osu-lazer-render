using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace osu.Desktop.Render
{
    /// <summary>
    /// "Shorts" mode: blurred cropped copy of the video as background, the video centred on top, optional image overlay with fades,
    /// video/audio fade in and out.
    /// Single pass: the filter graph (<see cref="BuildVideoGraph"/>) runs inside the renderer's own ffmpeg process on the piped frames, so the
    /// final 1080x1920 video is encoded exactly once. Only the video fade-out needs the total length, which is unknown while rendering
    /// (the replay ends when the game says so), so <see cref="ApplyFadeOut"/> re-encodes just the last GOP + fade-out seconds afterwards and
    /// splices them to the untouched rest with stream copy. The audio fades are applied by <see cref="AudioMuxer"/> (<see cref="AudioFades"/>).
    /// </summary>
    public class VerticalProcessor
    {
        private readonly RenderOptions o;

        public VerticalProcessor(RenderOptions o)
        {
            this.o = o;
        }

        public static bool IsEnabled(RenderOptions o) => o.Effective["Vertical"] == "true";

        private static string f(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);

        private static double D(RenderOptions o, string k) => double.Parse(o.Effective[k], CultureInfo.InvariantCulture);

        /// <summary>The validated overlay image path, or null when none is configured.</summary>
        public static string? ResolveImage(RenderOptions o)
        {
            string? image = o.Effective["VerticalImage"];
            if (string.IsNullOrWhiteSpace(image)) return null;

            image = Path.GetFullPath(image.Trim().Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            if (!File.Exists(image)) throw new RenderException($"Vertical image not found: {image}");
            return image;
        }

        /// <summary>
        /// filter_complex for the piped raw frames (input 0) and the optional image (input 1). Output label [v].
        /// The video fade-out is not part of it (see <see cref="ApplyFadeOut"/>).
        /// </summary>
        public static string BuildVideoGraph(RenderOptions o, string? image)
        {
            var e = o.Effective;
            int W = int.Parse(e["VerticalWidth"]), H = int.Parse(e["VerticalHeight"]);
            double fadeIn = D(o, "VerticalFadeIn");

            var sb = new StringBuilder();
            // the same conversion the normal output uses: RGBA -> output size -> bt709 limited range yuv420p
            sb.Append($"[0:v]scale={o.Width}:{o.Height}:flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p[src];");
            sb.Append($"[src]split[s1][s2];");
            sb.Append($"[s1]scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},gblur=sigma={f(D(o, "VerticalBlurSigma"))}[bg];");
            sb.Append($"[s2]scale={W}:-2[fg];");
            sb.Append("[bg][fg]overlay=0:(H-h)/2[base];");

            string cur = "base";

            if (image != null)
            {
                int maxW = int.Parse(e["VerticalImageMaxWidth"]);
                int gap = int.Parse(e["VerticalImageGap"]);
                double inS = D(o, "VerticalImageFadeInStart"), inD = D(o, "VerticalImageFadeInDuration");
                double outS = D(o, "VerticalImageFadeOutStart"), outD = D(o, "VerticalImageFadeOutDuration");
                double len = Math.Max(inS + inD, outS + outD);

                // Calculate the gameplay video height: fg is scaled to width W, maintaining aspect ratio (9:16)
                // fgH = round(W * 9 / 16)
                int fgH = (int)Math.Round(W * 9.0 / 16.0);

                sb.Append("[1:v]");
                // Scale image to maxW if specified, otherwise to frame width (W)
                if (maxW > 0)
                    sb.Append($"scale='min({maxW},iw)':-2,");
                else
                    sb.Append($"scale='{W}':-2,");
                sb.Append($"loop=loop=-1:size=1:start=0,fps={o.Fps},format=yuva420p,");
                if (inD > 0) sb.Append($"fade=t=in:st={f(inS)}:d={f(inD)}:alpha=1,");
                if (outD > 0) sb.Append($"fade=t=out:st={f(outS)}:d={f(outD)}:alpha=1,");
                sb.Append($"trim=duration={f(len)},setpts=PTS-STARTPTS[img];");
                // Position: overlay bottom edge sits above gameplay top, with gap
                // y = (H - fgH)/2 - h - gap, clamped >= 0
                sb.Append($"[base][img]overlay=(W-w)/2:'max(0,(H-{fgH})/2-h-{gap})':eof_action=pass[ov];");
                cur = "ov";
            }

            sb.Append($"[{cur}]");
            if (fadeIn > 0) sb.Append($"fade=t=in:st=0:d={f(fadeIn)},");
            sb.Append("format=yuv420p[v]");

            return sb.ToString();
        }

        /// <summary>Audio fade-in / fade-out filters (comma separated, empty when both are disabled); the fade-out is placed using the real duration.</summary>
        public static string AudioFades(RenderOptions o, double duration)
        {
            double fadeIn = D(o, "VerticalFadeIn"), fadeOut = D(o, "VerticalFadeOut");
            var af = new List<string>();
            if (fadeIn > 0) af.Add($"afade=t=in:st=0:d={f(fadeIn)}");
            if (fadeOut > 0) af.Add($"afade=t=out:st={f(Math.Max(0, duration - fadeOut))}:d={f(fadeOut)}");
            return string.Join(",", af);
        }

        /// <summary>
        /// Fade the last VerticalFadeOut seconds of the finished video to black. Only the part from the last keyframe before the fade
        /// to the end is decoded and re-encoded (a few seconds); everything before it is copied bit for bit and the pieces are concatenated.
        /// Returns <paramref name="input"/> itself when no fade-out is configured.
        /// </summary>
        public string ApplyFadeOut(string input, string output, long frames)
        {
            double fadeOut = D(o, "VerticalFadeOut");
            if (fadeOut <= 0 || frames <= 0) return input;

            double duration = frames / (double)o.Fps;
            double fadeStart = Math.Max(0, duration - fadeOut);

            // last keyframe at or before the fade start (the encoder emits closed GOPs, so the video can be split there without decoding)
            double k = MediaProbe.KeyframeTimes(o.FfmpegPath, input).Where(t => t <= fadeStart + 1e-6).DefaultIfEmpty(0).Max();
            long headFrames = (long)Math.Round(k * o.Fps);
            if (headFrames <= 0) k = 0;

            string dir = Path.GetDirectoryName(output)!;
            string tail = Path.Combine(dir, "fade_tail.mp4");

            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-ss", f(k), "-i", input, "-vf", $"fade=t=out:st={f(fadeStart - k)}:d={f(fadeOut)},format=yuv420p" };
            args.AddRange(VideoProfile.Args(o));
            args.AddRange(new[] { "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv", "-movflags", "+faststart", tail });
            run(args, "vertical fade-out");

            if (headFrames <= 0)
            {
                File.Move(tail, output, true);
                return output;
            }

            string head = Path.Combine(dir, "fade_head.mp4");
            run(new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", input, "-map", "0:v:0", "-c", "copy", "-frames:v", headFrames.ToString(CultureInfo.InvariantCulture), "-movflags", "+faststart", head }, "vertical fade-out (head)");

            string list = Path.Combine(dir, "fade_list.txt");
            File.WriteAllText(list, $"file '{head}'\nfile '{tail}'\n");
            run(new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", list, "-c", "copy", "-movflags", "+faststart", output }, "vertical fade-out (concat)");

            foreach (string t in new[] { head, tail, list })
                File.Delete(t);

            return output;
        }

        private void run(List<string> args, string what)
        {
            var psi = new ProcessStartInfo(o.FfmpegPath) { RedirectStandardError = true, UseShellExecute = false };
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            p.WaitForExit();

            if (p.ExitCode != 0)
                throw new InvalidOperationException($"ffmpeg {what} failed:\n{err.GetAwaiter().GetResult()}");
        }
    }
}
