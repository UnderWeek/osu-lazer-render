using System;
using System.IO;
using osu.Framework;

namespace osu.Desktop.Render
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            RenderOptions options;

            try
            {
                options = RenderOptions.Parse(args);
            }
            catch (ArgumentException e)
            {
                if (!string.IsNullOrEmpty(e.Message))
                    Console.Error.WriteLine($"error: {e.Message}\n");
                Console.Error.WriteLine(RenderOptions.USAGE);
                return string.IsNullOrEmpty(e.Message) ? 0 : 2;
            }

            if (!File.Exists(options.FfmpegPath))
            {
                string? found = findOnPath("ffmpeg");
                if (found == null)
                {
                    Console.Error.WriteLine("error: ffmpeg was not found. Install it (brew install ffmpeg) or pass --ffmpeg /path/to/ffmpeg");
                    return 2;
                }

                options.FfmpegPath = found;
            }

            // Window must never steal focus / activate the app, never show up in the dock.
            // (SDL reads hints from environment variables of the same name.)
            // NOTE: Environment.SetEnvironmentVariable does not touch the native environment on unix, so use setenv directly.
            setenv("SDL_MAC_BACKGROUND_APP", "1", 1);
            setenv("SDL_WINDOW_NO_ACTIVATION_WHEN_SHOWN", "1", 1);
            setenv("SDL_WINDOW_ACTIVATE_WHEN_SHOWN", "0", 1);

            if (options.Effective["Vertical"] == "true" && !string.IsNullOrWhiteSpace(options.Effective["VerticalImage"])
                && !File.Exists(Path.GetFullPath(options.Effective["VerticalImage"].Trim().Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))))
            {
                Console.Error.WriteLine($"error: vertical image not found: {options.Effective["VerticalImage"]}");
                return 2;
            }

            options.TempDirectory = Path.Combine(Path.GetTempPath(), "osu-replay-render-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(options.TempDirectory);

            RenderSession session;

            try
            {
                var hostOptions = new HostOptions
                {
                    // never bind the IPC channel: the renderer must never talk to a running game.
                    IPCPipeName = null,
                    FriendlyGameName = "osu! replay renderer",
                };

                using (var host = new RenderGameHost(options.RenderStorageName, hostOptions, options))
                using (var game = new RenderGame(options, host))
                {
                    session = game.Session;
                    host.Run(game);
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"error: {e.Message}");
                cleanup(options);
                return 1;
            }

            if ((options.ListSkins || options.Info) && session.Error == null)
                return 0;

            if (session.Error != null)
            {
                Console.Error.WriteLine(session.Error is RenderException ? $"error: {session.Error.Message}" : $"error: {session.Error}");
                cleanup(options);
                return 1;
            }

            if (!session.Completed)
            {
                Console.Error.WriteLine("error: rendering did not complete.");
                cleanup(options);
                return 1;
            }

            try
            {
                if (VerticalProcessor.IsEnabled(options))
                {
                    // the vertical graph already ran inside the encoder; only the fade-out (needs the final length) is added here.
                    Console.WriteLine($"Vertical fade-out ({options.Effective["VerticalWidth"]}x{options.Effective["VerticalHeight"]}, {session.FrameTrackTimes.Count / (double)options.Fps:F1}s)...");
                    session.VideoOnlyPath = new VerticalProcessor(options).ApplyFadeOut(session.VideoOnlyPath!, Path.Combine(options.TempDirectory, "video_faded.mp4"), session.FrameTrackTimes.Count);
                }

                new AudioMuxer(options, session).Run();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"error: audio/mux failed: {e}");
                cleanup(options);
                return 1;
            }

            cleanup(options);
            Console.WriteLine($"Done: {options.OutputPath}");
            return 0;
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "setenv")]
        private static extern int setenv(string name, string value, int overwrite);

        private static void cleanup(RenderOptions o)
        {
            if (o.KeepTemp) return;

            try
            {
                Directory.Delete(o.TempDirectory, true);
            }
            catch
            {
            }
        }

        private static string? findOnPath(string name)
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':'))
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }

            return null;
        }
    }
}
