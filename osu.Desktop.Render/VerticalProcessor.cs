using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace osu.Desktop.Render
{
    /// <summary>
    /// "Shorts" post-processing: blurred cropped copy of the video as background, the video centred on top, optional image overlay with fades,
    /// video/audio fade in and out (fade-out is placed using the real duration, so no reverse filters / whole-clip buffering are needed).
    /// </summary>
    public class VerticalProcessor
    {
        private readonly RenderOptions o;

        public VerticalProcessor(RenderOptions o)
        {
            this.o = o;
        }

        private static string f(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);

        private string ffprobePath()
        {
            string? dir = Path.GetDirectoryName(o.FfmpegPath);
            string candidate = dir != null ? Path.Combine(dir, "ffprobe") : "ffprobe";
            return File.Exists(candidate) ? candidate : "ffprobe";
        }

        private double probeDuration(string input)
        {
            var psi = new ProcessStartInfo(ffprobePath()) { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (string a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", input })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string text = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return double.Parse(text, CultureInfo.InvariantCulture);
        }

        public string BuildFilter(double duration, string? image)
        {
            var e = o.Effective;
            double D(string k) => double.Parse(e[k], CultureInfo.InvariantCulture);
            int W = int.Parse(e["VerticalWidth"]), H = int.Parse(e["VerticalHeight"]);
            double fadeIn = D("VerticalFadeIn"), fadeOut = D("VerticalFadeOut");

            var sb = new StringBuilder();
            sb.Append($"[0:v]scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},gblur=sigma={f(D("VerticalBlurSigma"))}[bg];");
            sb.Append($"[0:v]scale={W}:-2[fg];");
            sb.Append("[bg][fg]overlay=0:(H-h)/2[base];");

            string cur = "base";

            if (image != null)
            {
                int maxW = int.Parse(e["VerticalImageMaxWidth"]);
                double inS = D("VerticalImageFadeInStart"), inD = D("VerticalImageFadeInDuration");
                double outS = D("VerticalImageFadeOutStart"), outD = D("VerticalImageFadeOutDuration");
                double len = Math.Max(inS + inD, outS + outD);

                sb.Append("[1:v]");
                if (maxW > 0) sb.Append($"scale='min({maxW},iw)':-2,");
                sb.Append($"loop=loop=-1:size=1:start=0,fps={o.Fps},format=yuva420p,");
                if (inD > 0) sb.Append($"fade=t=in:st={f(inS)}:d={f(inD)}:alpha=1,");
                if (outD > 0) sb.Append($"fade=t=out:st={f(outS)}:d={f(outD)}:alpha=1,");
                sb.Append($"trim=duration={f(len)},setpts=PTS-STARTPTS[img];");
                sb.Append($"[base][img]overlay=(W-w)/2:{e["VerticalImageY"]}:eof_action=pass[ov];");
                cur = "ov";
            }

            sb.Append($"[{cur}]");
            if (fadeIn > 0) sb.Append($"fade=t=in:st=0:d={f(fadeIn)},");
            if (fadeOut > 0) sb.Append($"fade=t=out:st={f(Math.Max(0, duration - fadeOut))}:d={f(fadeOut)},");
            sb.Append("format=yuv420p[v];");

            var af = new List<string>();
            if (fadeIn > 0) af.Add($"afade=t=in:st=0:d={f(fadeIn)}");
            if (fadeOut > 0) af.Add($"afade=t=out:st={f(Math.Max(0, duration - fadeOut))}:d={f(fadeOut)}");
            sb.Append($"[0:a]{(af.Count > 0 ? string.Join(",", af) : "anull")}[a]");

            return sb.ToString();
        }

        public void Run(string input, string output)
        {
            string? image = o.Effective["VerticalImage"];
            if (string.IsNullOrWhiteSpace(image)) image = null;
            else
            {
                image = Path.GetFullPath(image.Trim().Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
                if (!File.Exists(image)) throw new RenderException($"Vertical image not found: {image}");
            }

            double duration = probeDuration(input);
            Console.WriteLine($"Vertical post-processing ({o.Effective["VerticalWidth"]}x{o.Effective["VerticalHeight"]}, {duration:F1}s{(image != null ? ", with image" : string.Empty)})...");

            var psi = new ProcessStartInfo(o.FfmpegPath) { RedirectStandardError = true, UseShellExecute = false };
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", input };
            if (image != null) { args.Add("-i"); args.Add(image); }
            args.AddRange(new[] { "-filter_complex", BuildFilter(duration, image), "-map", "[v]", "-map", "[a]", "-r", o.Fps.ToString() });

            if (o.Encoder == "h264_videotoolbox")
                args.AddRange(new[] { "-c:v", "h264_videotoolbox", "-q:v", "65", "-allow_sw", "1" });
            else
                args.AddRange(new[] { "-c:v", "libx264", "-preset", o.Preset ?? "slow", "-crf", o.Crf.ToString() });

            args.AddRange(new[] { "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output });
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            p.WaitForExit();

            if (p.ExitCode != 0)
                throw new InvalidOperationException($"ffmpeg vertical post-process failed:\n{err.GetAwaiter().GetResult()}");
        }
    }
}
