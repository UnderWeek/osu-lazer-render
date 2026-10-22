using System;
using System.Collections.Generic;
using System.IO;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Command line options of the replay renderer plus the settings layers (see <see cref="RenderSettings"/>).
    /// </summary>
    public class RenderOptions
    {
        public string ReplayPath = string.Empty;
        public string OutputPath = string.Empty;
        public int Width = 1920;
        public int Height = 1080;
        public int Fps = 60;
        public string Encoder = "libx264";
        public int Crf = 18;

        /// <summary>Optional limit (in seconds of produced video) for testing.</summary>
        public double? DurationLimit;

        /// <summary>The user's real osu! data directory. READ ONLY.</summary>
        public string UserDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu");

        /// <summary>Name of the renderer's own storage directory (sibling of the user's data dir).</summary>
        public string RenderStorageName = "osu-replay-render";

        public string FfmpegPath = "/opt/homebrew/bin/ffmpeg";

        /// <summary>Settings layers (canonical keys): render-settings.ini and command line.</summary>
        public Dictionary<string, string> ConfigLayer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> CliLayer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string? ConfigPath;
        public bool ListSkins;
        public bool Info;
        public string? Preset;
        public bool Json;
        public double StartSeconds;

        /// <summary>Final values of every setting; filled by <see cref="Resolve"/>.</summary>
        public Dictionary<string, string> Effective = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Which layer each effective value came from (for display).</summary>
        public Dictionary<string, string> Source = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether a path is the user's osu! data directory or inside it (that directory is strictly read-only).</summary>
        public bool IsInsideUserData(string path)
        {
            string dir = Path.GetFullPath(UserDataPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            return (full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Default output: next to the replay, except when the replay lives in the osu! data dir (then ~/Movies/osu-lazer-render).</summary>
        public string DefaultOutputFor(string replayPath)
        {
            if (!IsInsideUserData(replayPath))
                return Path.ChangeExtension(replayPath, ".mp4");

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "osu-lazer-render", Path.GetFileNameWithoutExtension(replayPath) + ".mp4");
        }

        public bool UseUserSettings => Effective.TryGetValue("UseUserSettings", out string? v) && v == "true";

        public string? Renderer;

        /// <summary>Actually show the window (by default it is never shown to avoid stealing focus).</summary>
        public bool ShowWindow;

        public bool KeepTemp;

        public string TempDirectory = string.Empty;

        /// <summary>
        /// Size of the frames that are actually rendered and read back. Equals the output size unless the output is smaller than the
        /// minimum window size, in which case the game is rendered at a multiple and downscaled by ffmpeg (supersampling).
        /// </summary>
        public int RenderWidth;

        public int RenderHeight;

        /// <summary>
        /// Combine all layers: defaults &lt; user's game.ini (if enabled) &lt; config file &lt; command line.
        /// </summary>
        public void Resolve(Dictionary<string, string>? userLayer)
        {
            Effective.Clear();
            Source.Clear();

            foreach (var d in RenderSettings.Defs)
            {
                Effective[d.Key] = d.Default;
                Source[d.Key] = "default";
            }

            if (userLayer != null)
            {
                foreach (var kv in userLayer)
                {
                    Effective[kv.Key] = kv.Value;
                    Source[kv.Key] = "game.ini";
                }
            }

            foreach (var kv in ConfigLayer)
            {
                Effective[kv.Key] = kv.Value;
                Source[kv.Key] = "render-settings.ini";
            }

            foreach (var kv in CliLayer)
            {
                Effective[kv.Key] = kv.Value;
                Source[kv.Key] = "command line";
            }

            applyBasics();
        }

        private void applyBasics()
        {
            if (Effective["Vertical"] == "true" && Source["Width"] != "command line" && Source["Height"] != "command line")
            {
                // the 16:9 source is scaled to the vertical width anyway; render it at 1080p (unless the size was given explicitly on the command line).
                Effective["Width"] = "1920";
                Effective["Height"] = "1080";
            }

            Width = int.Parse(Effective["Width"]) & ~1; // yuv420p needs even dimensions
            Height = int.Parse(Effective["Height"]) & ~1;
            Fps = int.Parse(Effective["Fps"]);
            Encoder = VideoProfile.EncoderName(this);
            Crf = int.Parse(Effective["Crf"]);
        }

        private void set(Dictionary<string, string> layer, string key, string value)
        {
            var def = RenderSettings.Find(key) ?? throw new ArgumentException($"Unknown setting '{key}'");
            layer[def.Key] = RenderSettings.Normalise(def, value);
        }

        public static RenderOptions Parse(string[] args)
        {
            var o = new RenderOptions();
            var positional = new List<string>();
            string? configArg = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];

                string next()
                {
                    if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for {a}");

                    return args[++i];
                }

                switch (a)
                {
                    case "-o":
                    case "--output":
                        o.OutputPath = next();
                        break;

                    case "--width": o.set(o.CliLayer, "Width", next()); break;
                    case "--height": o.set(o.CliLayer, "Height", next()); break;
                    case "--fps": o.set(o.CliLayer, "Fps", next()); break;
                    case "--quality": o.set(o.CliLayer, "Quality", next()); break;
                    case "--codec": o.set(o.CliLayer, "Codec", next()); break;
                    case "--encoder": o.set(o.CliLayer, "Encoder", next()); break;
                    case "--crf": o.set(o.CliLayer, "Crf", next()); break;
                    case "--skin": o.set(o.CliLayer, "Skin", next()); break;
                    case "--dim": o.set(o.CliLayer, "BackgroundDim", next()); break;
                    case "--blur": o.set(o.CliLayer, "BackgroundBlur", next()); break;
                    case "--hud": o.set(o.CliLayer, "HUDVisibilityMode", next()); break;
                    case "--no-storyboard": o.set(o.CliLayer, "ShowStoryboard", "false"); break;
                    case "--storyboard": o.set(o.CliLayer, "ShowStoryboard", "true"); break;
                    case "--skip-intro": o.set(o.CliLayer, "SkipIntro", "true"); break;
                    case "--video": o.set(o.CliLayer, "ShowVideo", "true"); break;
                    case "--use-user-settings": o.set(o.CliLayer, "UseUserSettings", "true"); break;

                    case "--set":
                    {
                        string kv = next();
                        int eq = kv.IndexOf('=');
                        if (eq < 0) throw new ArgumentException("--set expects Key=Value");
                        o.set(o.CliLayer, kv.Substring(0, eq).Trim(), kv.Substring(eq + 1));
                        break;
                    }

                    case "--config": configArg = next(); break;
                    case "--list-skins": o.ListSkins = true; break;
                    case "--info": o.Info = true; break;
                    case "--preset": o.Preset = next(); break;
                    case "--json": o.Json = true; break;
                    case "--start": o.StartSeconds = double.Parse(next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--vertical": o.set(o.CliLayer, "Vertical", "true"); break;
                    case "--vertical-image": o.set(o.CliLayer, "VerticalImage", next()); break;

                    case "--duration-limit":
                        o.DurationLimit = double.Parse(next(), System.Globalization.CultureInfo.InvariantCulture);
                        break;

                    case "--ffmpeg": o.FfmpegPath = next(); break;
                    case "--renderer": o.Renderer = next(); break;
                    case "--show-window": o.ShowWindow = true; break;
                    case "--keep-temp": o.KeepTemp = true; break;

                    case "-h":
                    case "--help":
                        throw new ArgumentException(string.Empty);

                    default:
                        if (a.StartsWith('-')) throw new ArgumentException($"Unknown option {a}");

                        positional.Add(a);
                        break;
                }
            }

            // Settings files: render-settings.default.ini (tracked, pristine) is the base; the user's own render-settings.ini
            // (or --config FILE) is layered on top, so keys missing from an old user file still get the default values.
            string? root = Environment.GetEnvironmentVariable("OSU_RENDER_ROOT") is { Length: > 0 } r ? r : null;
            string? defaultFile = root != null ? Path.Combine(root, "render-settings.default.ini") : null;
            string? userFile = root != null ? Path.Combine(root, "render-settings.ini") : null;

            if (configArg != null)
            {
                userFile = Path.GetFullPath(configArg);
                if (!File.Exists(userFile)) throw new ArgumentException($"Config file not found: {userFile}");
            }

            if (defaultFile != null && File.Exists(defaultFile))
            {
                foreach (var kv in RenderSettings.ParseFile(defaultFile))
                    o.ConfigLayer[kv.Key] = kv.Value;
                o.ConfigPath = defaultFile;
            }

            if (userFile != null && File.Exists(userFile))
            {
                foreach (var kv in RenderSettings.ParseFile(userFile))
                    o.ConfigLayer[kv.Key] = kv.Value;
                o.ConfigPath = userFile;
            }

            // an explicit --crf means "I pick the quality myself" unless a preset was also requested on the command line.
            if (o.CliLayer.ContainsKey("Crf") && !o.CliLayer.ContainsKey("Quality"))
                o.CliLayer["Quality"] = VideoProfile.Custom;

            o.Resolve(null);

            if (o.ListSkins)
                return o;

            if (o.Info)
                o.OutputPath = "unused";

            if (positional.Count != 1) throw new ArgumentException("Exactly one replay (.osr) path is required.");
            if (o.StartSeconds < 0) throw new ArgumentException("--start must be >= 0");

            o.ReplayPath = Path.GetFullPath(positional[0]);
            if (!File.Exists(o.ReplayPath)) throw new ArgumentException($"Replay file not found: {o.ReplayPath}");

            if (o.Info) { o.ReplayPath = Path.GetFullPath(positional[0]); return o; }

            if (string.IsNullOrEmpty(o.OutputPath))
                o.OutputPath = o.DefaultOutputFor(o.ReplayPath);
            o.OutputPath = Path.GetFullPath(o.OutputPath);

            if (o.IsInsideUserData(o.OutputPath))
                throw new ArgumentException($"Refusing to write the output into your osu! data directory ({o.UserDataPath}): {o.OutputPath}\nChoose another location with -o.");

            Directory.CreateDirectory(Path.GetDirectoryName(o.OutputPath)!);

            return o;
        }

        public const string USAGE = @"Usage: render.sh replay.osr [-o out.mp4] [--width 1920] [--height 1080] [--fps 60]
                          [--skin user|default|classic|NAME] [--dim 0..1] [--blur 0..1] [--hud always|never|hide]
                          [--no-storyboard] [--video] [--skip-intro] [--duration-limit SECONDS] [--start SECONDS]
                          [--vertical] [--vertical-image FILE.png] [--preset ultrafast..slow]
                          [--config FILE] [--set Key=Value] [--use-user-settings]
                          [--quality compact|balanced|high|custom] [--codec h264|hevc]
                          [--encoder libx264|h264_videotoolbox] [--crf 18 (with --quality custom)]
       render.sh --list-skins [--json]
       render.sh replay.osr --info   (prints JSON)
Settings live in render-settings.ini (see README.md); command line options override the file.";
    }
}
