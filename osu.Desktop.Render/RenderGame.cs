using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.IO.Stores;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Game;
using osu.Game.Audio;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Graphics.Containers;
using osu.Game.Online.API;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects.Types;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using osu.Game.Screens;
using osu.Game.Skinning;
using SixLabors.ImageSharp;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Headless-ish game which loads a replay, plays it through the regular <see cref="osu.Game.Screens.Play.ReplayPlayer"/>
    /// on a frame-stepped clock and hands every rendered frame to ffmpeg.
    /// </summary>
    public partial class RenderGame : OsuGameBase
    {
        private readonly RenderOptions options;
        private readonly RenderGameHost renderHost;
        public readonly RenderSession Session = new RenderSession();

        private StoragePreparer preparer = null!;
        private RealmAccess realmAccess = null!;
        private OsuScreenStack screenStack = null!;
        private RenderReplayPlayer? player;
        private Score? score;

        private VideoEncoder? encoder;
        private AsyncReadback? readback;
        private volatile bool captureStarted;
        private long captureStartFrame;
        private long captured;
        private long? endAtFrame;
        private volatile bool finishing;
        private volatile bool captureArmed;
        private double playbackRate = 1;
        private long? runStartFrame;
        private bool listed;
        private byte[]? lastFrame;
        private readonly Stopwatch wall = Stopwatch.StartNew();
        private readonly Stopwatch captureWall = new Stopwatch();
        private double lastTrackTime;
        private bool lastTrackRunning;
        private int sizeWaitFrames;
        private bool playerPushed;
        private double hardEndGameTime = double.MaxValue;
        private IResourceStore<byte[]>? rulesetResources;
        private string activeSkinId = SkinInfoDefaults.ARGON;

        public RenderGame(RenderOptions options, RenderGameHost host)
        {
            this.options = options;
            renderHost = host;

            // never talk to any server. The dummy api is never logged in.
            API = new DummyAPIAccess();
        }

        protected override Storage CreateStorage(GameHost host, Storage defaultStorage)
        {
            // Our own storage, never the one of the real game (OsuStorage would also honour a custom storage location).
            preparer = new StoragePreparer(options, defaultStorage.GetFullPath("."));
            Logger.Log($"Renderer storage: {preparer.TargetPath}");
            preparer.Prepare();
            return defaultStorage;
        }

        protected override Container CreateScalingContainer() => new ScalingContainer(ScalingMode.Everything);

        protected override void LoadComplete()
        {
            base.LoadComplete();

            try
            {
                realmAccess = Dependencies.Get<RealmAccess>();
                renderHost.SetMinWindowSize(new System.Drawing.Size(100, 100));

                var globalClock = ClockPatcher.FindClock(this) ?? throw new InvalidOperationException("Global beatmap clock not found");
                ClockPatcher.Patch(globalClock, renderHost.Clock);

                if (API is DummyAPIAccess dummy)
                {
                    Add(dummy);
                    dummy.Logout();
                }

                // Make the beatmap track a deterministic, frame stepped, silent track so the gameplay clock never depends on real time.
                WorkingBeatmap.TrackOverrideFactory = _ => new DeterministicTrack(renderHost.Clock, audioLengthMs);

                typeof(osu.Game.Graphics.Cursor.GlobalCursorDisplay).GetField("ShowCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.SetValue(GlobalCursorDisplay, false);

                if (options.ListSkins)
                {
                    listSkins();
                    listed = true;
                    Schedule(() => renderHost.Exit());
                    renderHost.FrameRendered += onFrameRendered;
                    return;
                }

                if (options.Info)
                {
                    loadScore();
                    printInfo();
                    listed = true;
                    Schedule(() => renderHost.Exit());
                    renderHost.FrameRendered += onFrameRendered;
                    return;
                }

                setupSkin();
                printSettings();
                loadScore();

                Add(screenStack = new OsuScreenStack { RelativeSizeAxes = Axes.Both });
                Add(new FrameMarker(renderHost));

                if (options.Effective["BackgroundParallax"] == "true")
                    Add(new BackgroundParallaxDriver(screenStack, float.Parse(options.Effective["BackgroundParallaxAmount"], System.Globalization.CultureInfo.InvariantCulture)));
            }
            catch (Exception e)
            {
                fail(e);
            }

            renderHost.FrameRendered += onFrameRendered;
            renderHost.UpdateFrameCompleted += onUpdateFrameCompleted;
        }

        /// <summary>
        /// Length of the deterministic beatmap track in ms: the real duration of the audio file (probed once, before the beatmap is selected,
        /// because the track is loaded asynchronously and must be ready quickly). BeatmapInfo.Length is only the playable part
        /// (first to last object) and would end the music far too early. The music simply ends when the file ends.
        /// Unknown (e.g. the default dummy beatmap) means effectively unbounded.
        /// </summary>
        private double audioLengthMs = 3600 * 1000;

        private void probeAudioLength(WorkingBeatmap wb)
        {
            string? audio = wb.Metadata?.AudioFile;

            if (!string.IsNullOrEmpty(audio) && Session.BeatmapFiles.TryGetValue(audio, out string? path)
                && MediaProbe.Duration(options.FfmpegPath, path) is double seconds)
                audioLengthMs = seconds * 1000;
        }

        #region setup

        private void setupSkin()
        {
            const string classic_guid = "81f02cd3-eec6-4865-ac23-fae26a386187";

            var all = realmAccess.Run(r => r.All<SkinInfo>().ToList().Where(sk => !sk.DeletePending).Select(sk => (sk.ID, sk.Name)).ToList());

            string spec = options.Effective["Skin"];
            Guid? chosen = null;

            switch (spec.ToLowerInvariant())
            {
                case "user":
                    if (preparer.UserSkinId != null && Guid.TryParse(preparer.UserSkinId, out var ug))
                        chosen = ug;
                    else
                        Console.WriteLine("warning: could not determine your current skin, using the default skin.");
                    break;

                case "default":
                case "argon":
                    chosen = Guid.Parse(SkinInfoDefaults.ARGON);
                    break;

                case "classic":
                    chosen = Guid.Parse(classic_guid);
                    break;

                default:
                    var match = all.Where(sk => string.Equals(sk.Name, spec, StringComparison.OrdinalIgnoreCase) || sk.ID.ToString().Equals(spec, StringComparison.OrdinalIgnoreCase)).ToList();

                    if (match.Count == 0)
                        throw new RenderException($"Skin '{spec}' was not found. Available skins:\n  " + string.Join("\n  ", all.Select(sk => sk.Name).Distinct().OrderBy(n => n)) + "\n(plus the keywords: user, default, classic)");

                    chosen = match[0].ID;
                    break;
            }

            string skinId = chosen?.ToString() ?? SkinInfoDefaults.ARGON;
            resolvedSkinName = all.FirstOrDefault(sk => sk.ID == chosen).Name ?? spec;

            var files = realmAccess.Run(r =>
            {
                var skin = chosen == null ? null : r.Find<SkinInfo>(chosen.Value);
                return skin?.Files.Select(f => (f.Filename, f.File.Hash)).ToList();
            });

            if (files != null && files.Count > 0)
            {
                int copied = 0;

                foreach (var (name, hash) in files)
                {
                    if (preparer.CopyHashedFile(hash))
                    {
                        Session.SkinFiles[name] = Path.Combine(preparer.TargetPath, "files", hash.Substring(0, 1), hash.Substring(0, 2), hash);
                        copied++;
                    }
                }

                Logger.Log($"Using skin {resolvedSkinName} {skinId} ({copied}/{files.Count} files).");
            }

            activeSkinId = skinId;
            SkinManager.SetSkinFromConfiguration(skinId);
        }

        private string resolvedSkinName = string.Empty;

        private void printInfo()
        {
            var si = score!.ScoreInfo;
            var bi = si.BeatmapInfo;
            var info = new
            {
                player = si.User.Username,
                artist = bi?.Metadata.Artist,
                title = bi?.Metadata.Title,
                version = bi?.DifficultyName,
                mapper = bi?.Metadata.Author.Username,
                display = bi?.GetDisplayTitle(),
                mods = si.Mods.Select(m => m.Acronym).ToArray(),
                ruleset = si.Ruleset.ShortName,
                total_score = si.TotalScore,
                accuracy = si.Accuracy,
                max_combo = si.MaxCombo,
                rank = si.Rank.ToString(),
                date = si.Date.ToString("u"),
                length_ms = bi?.Length ?? 0,
                replay_end_ms = score.Replay.Frames.Count > 0 ? score.Replay.Frames.Max(f => f.Time) : 0,
                rate = playbackRate,
                background = bi?.Metadata.BackgroundFile is { Length: > 0 } bg && Session.BeatmapFiles.TryGetValue(bg, out string? bgPath) ? bgPath : null,
                statistics = si.Statistics.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
            };
            Console.WriteLine("OSU_RENDER_INFO:" + System.Text.Json.JsonSerializer.Serialize(info));
        }

        private void printSettings()
        {
            Console.WriteLine("Effective settings:");

            foreach (var d in RenderSettings.Defs)
            {
                string v = options.Effective[d.Key];
                if (d.Key == "Skin") v += $" -> {resolvedSkinName}";
                Console.WriteLine($"  {d.Key,-27} = {v,-22} ({options.Source[d.Key]})");
            }

            if (options.ConfigPath != null) Console.WriteLine($"  config file: {options.ConfigPath}");
        }

        private void listSkins()
        {
            var all = realmAccess.Run(r => r.All<SkinInfo>().ToList().Where(sk => !sk.DeletePending).Select(sk => (sk.ID, sk.Name)).ToList());

            if (options.Json)
            {
                var arr = all.OrderBy(sk => sk.Name).Select(sk => new
                {
                    id = sk.ID.ToString(),
                    name = sk.Name,
                    current = preparer.UserSkinId != null && sk.ID.ToString().Equals(preparer.UserSkinId, StringComparison.OrdinalIgnoreCase),
                });
                Console.WriteLine("OSU_RENDER_SKINS:" + System.Text.Json.JsonSerializer.Serialize(arr));
                return;
            }

            Console.WriteLine("Skins in your osu! library (use the name with --skin or 'Skin = ' in render-settings.ini):");
            foreach (var sk in all.OrderBy(sk => sk.Name))
                Console.WriteLine($"  {sk.Name}" + (preparer.UserSkinId != null && sk.ID.ToString().Equals(preparer.UserSkinId, StringComparison.OrdinalIgnoreCase) ? "   <- your current skin ('user')" : string.Empty));
            Console.WriteLine("Keywords: user (your current skin), default (argon), classic");
        }

        private void loadScore()
        {
            var decoder = new RenderScoreDecoder(RulesetStore, realmAccess, BeatmapManager, preparer, Session, options.Effective["ShowVideo"] == "true");

            using (var stream = File.OpenRead(options.ReplayPath))
            {
                try
                {
                    score = decoder.Parse(stream);
                }
                catch (Exception e) when (e is not LegacyScoreDecoder.BeatmapNotFoundException && e is not RenderException)
                {
                    throw new RenderException($"Could not read '{Path.GetFileName(options.ReplayPath)}' as an osu! replay ({e.GetType().Name}: {e.Message}).");
                }
                catch (LegacyScoreDecoder.BeatmapNotFoundException e)
                {
                    throw new RenderException($"The replay's beatmap (MD5 {e.Hash}) is not present in your osu! library, so it cannot be rendered.\nDownload / import the beatmap in osu! first, then try again.");
                }
            }

            if (score.Replay.Frames.Count == 0)
                throw new RenderException("The replay contains no replay frames.");

            var scoreInfo = score.ScoreInfo;
            Session.MasterVolume = preparer.MasterVolume;
            Session.MusicVolume = preparer.MusicVolume;
            Session.EffectVolume = preparer.EffectVolume;
            Session.HitsoundVolume = preparer.HitsoundVolume;
            Session.PositionalLevel = preparer.PositionalLevel;
            rulesetResources = scoreInfo.Ruleset.CreateInstance().CreateResourceStore();

            double rate = 1;
            foreach (var mod in scoreInfo.Mods.OfType<IApplicableToRate>())
                rate = mod.ApplyToRate(0, rate);
            playbackRate = rate;
            Session.PitchAdjusted = scoreInfo.Mods.Any(m => m.Acronym == "NC" || m.Acronym == "DC");

            Logger.Log($"Replay: {scoreInfo.User.Username} on {scoreInfo.BeatmapInfo?.GetDisplayTitle()} [{scoreInfo.Ruleset.ShortName}] mods=[{string.Join(",", scoreInfo.Mods.Select(m => m.Acronym))}] rate={rate}");
            Console.WriteLine($"Rendering replay by {scoreInfo.User.Username}: {scoreInfo.BeatmapInfo?.GetDisplayTitle()} [{scoreInfo.Ruleset.ShortName}] mods=[{string.Join(",", scoreInfo.Mods.Select(m => m.Acronym))}]");

            Ruleset.Value = scoreInfo.Ruleset;
            var working = BeatmapManager.GetWorkingBeatmap(scoreInfo.BeatmapInfo);
            probeAudioLength(working);
            Beatmap.Value = working;
            SelectedMods.Value = scoreInfo.Mods;

            var beatmap = Beatmap.Value;
            string? audio = beatmap.Metadata.AudioFile;
            if (!string.IsNullOrEmpty(audio) && Session.BeatmapFiles.TryGetValue(audio, out string? audioPath))
                Session.AudioFilePath = audioPath;

            double lastFrameTime = score.Replay.Frames.Max(f => f.Time);
            hardEndGameTime = Math.Max(lastFrameTime, beatmap.BeatmapInfo.Length) + 15000;
        }

        #endregion

        protected override void Update()
        {
            base.Update();

            if (finishing || listed || screenStack == null || score == null)
                return;

            if (!playerPushed)
            {
                // make sure the backbuffer has exactly the requested size before gameplay starts.
                var size = renderHost.ClientSizeInPixels;
                float scale = renderHost.WindowScale;

                // the game window has a minimum size (640x480 points). Smaller outputs are rendered at a multiple and downscaled.
                int k = 1;
                while (options.Width * k / scale < 100 || options.Height * k / scale < 100)
                    k++;

                int targetW = options.Width * k, targetH = options.Height * k;

                if ((size.Width != targetW || size.Height != targetH) && sizeWaitFrames < 300)
                {
                    sizeWaitFrames++;

                    if (sizeWaitFrames % 10 == 1)
                    {
                        var pts = new System.Drawing.Size((int)Math.Round(targetW / scale), (int)Math.Round(targetH / scale));
                        Logger.Log($"Backbuffer is {size.Width}x{size.Height} (scale {scale}), requesting window size {pts.Width}x{pts.Height} points");
                        renderHost.SetWindowedSize(pts);
                    }

                    return;
                }

                if (size.Width != targetW || size.Height != targetH)
                {
                    Logger.Log($"Could not obtain a {targetW}x{targetH} backbuffer (got {size.Width}x{size.Height}).", LoggingTarget.Runtime, LogLevel.Important);
                    Console.WriteLine($"warning: could not obtain a {targetW}x{targetH} render surface (got {size.Width}x{size.Height}); the picture will be stretched to {options.Width}x{options.Height}.");
                }

                options.RenderWidth = size.Width;
                options.RenderHeight = size.Height;
                Console.WriteLine($"Render surface: {size.Width}x{size.Height}" + (size.Width != options.Width ? $" (downscaled to {options.Width}x{options.Height})" : string.Empty));

                player = new RenderReplayPlayer(score, renderHost.Clock, onJudgement, options.Effective["ShowLeaderboard"] == "true", options.Effective["ShowHealthDisplay"] == "true", options.Effective["SkipIntro"] == "true", CursorEffectsConfig.FromSettings(options.Effective, options.Width));
                player.HudSettings = options.Effective;

                if (!applyRulesetSettings())
                {
                    player = null;
                    return; // the ruleset config cache isn't loaded yet, retry next frame
                }

                screenStack.Push(player);
                playerPushed = true;

                // render offscreen when the GPU path can be used (decided again, with the same inputs, when capturing starts).
                renderHost.WantOffscreen = wantGpuPath() || Environment.GetEnvironmentVariable("OSU_RENDER_FORCE_OFFSCREEN") == "1";
                return;
            }

            if (debugLog && player != null)
            {
                if (player.IsLoaded && !dbgLoaded) { dbgLoaded = true; Console.Error.WriteLine($"[dbg] player loaded at frame {renderHost.Clock.FrameIndex} t={Environment.TickCount64 - dbgT0} ms"); }
                if (player.GameplayRunning && !dbgRunning) { dbgRunning = true; Console.Error.WriteLine($"[dbg] gameplay running at frame {renderHost.Clock.FrameIndex} t={Environment.TickCount64 - dbgT0} ms skipPending={player.SkipPending}"); }
            }

            if (!captureStarted && player != null && player.IsLoaded && player.GameplayRunning && !player.SkipPending)
            {
                runStartFrame ??= renderHost.Clock.FrameIndex;

                if (renderHost.Clock.FrameIndex - runStartFrame.Value >= (long)Math.Round(options.StartSeconds * options.Fps))
                {
                    captureArmed = true;
                    renderHost.SkipDraw = false;
                }
                else
                    renderHost.SkipDraw = true;

                wall.Restart();
            }

            if (wall.Elapsed.TotalSeconds > 120 && !captureStarted)
                fail(new RenderException("Timed out waiting for gameplay to start."));
        }

        /// <summary>Gameplay visuals of the osu! ruleset (snaking, ripples, border, ...), set on the renderer's own ruleset config (its storage copy only).</summary>
        private bool applyRulesetSettings()
        {
            var cache = Dependencies.Get<osu.Game.Rulesets.IRulesetConfigCache>();

            if (cache is Drawable { IsLoaded: false })
                return false;

            if (cache.GetConfigFor(new osu.Game.Rulesets.Osu.OsuRuleset()) is not osu.Game.Rulesets.Osu.Configuration.OsuRulesetConfigManager cfg)
                return true;

            var eff = options.Effective;

            void setBool(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting s, string key)
            {
                // with UseUserSettings the user's own ruleset settings stay unless the key is set explicitly
                if (options.UseUserSettings && options.Source[key] == "default") return;
                cfg.SetValue(s, eff[key] == "true");
            }

            setBool(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting.SnakingInSliders, "SnakingInSliders");
            setBool(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting.SnakingOutSliders, "SnakingOutSliders");
            setBool(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting.ShowCursorRipples, "ShowCursorRipples");
            setBool(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting.ShowCursorTrail, "ShowCursorTrail");
            setBool(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting.HitAnimations, "HitAnimations");

            if (!(options.UseUserSettings && options.Source["PlayfieldBorderStyle"] == "default"))
                cfg.SetValue(osu.Game.Rulesets.Osu.Configuration.OsuRulesetSetting.PlayfieldBorderStyle, Enum.Parse<osu.Game.Rulesets.UI.PlayfieldBorderStyle>(eff["PlayfieldBorderStyle"]));

            return true;
        }

        private void onJudgement(osu.Game.Rulesets.Judgements.JudgementResult result)
        {
            if (!captureStarted || !result.IsHit)
                return;

            var samples = result.HitObject.Samples;
            if (samples == null || samples.Count == 0)
                return;

            double? balance = null;
            if (result.HitObject is IHasXPosition x)
                balance = Math.Clamp(x.X / 512.0, 0, 1) * 2 - 1;

            var keys = new List<(string, int)>();

            foreach (var hs in samples.OfType<HitSampleInfo>())
            {
                string key = $"{hs.Bank}|{hs.Name}|{hs.Suffix}|{hs.UseBeatmapSamples}";

                if (!Session.Samples.ContainsKey(key))
                    Session.Samples[key] = resolveSample(hs);

                if (Session.Samples[key] != null)
                    keys.Add((key, hs.Volume == 0 ? 100 : hs.Volume));
            }

            if (keys.Count == 0)
                return;

            lock (Session.Hitsounds)
                Session.Hitsounds.Add(new HitsoundEvent(renderHost.Clock.FrameIndex - captureStartFrame, keys, balance));
        }

        #region hit sample resolution

        private static readonly string[] sample_extensions = { ".wav", ".ogg", ".mp3" };

        /// <summary>
        /// Finds the audio file for a hit sample, following the game's lookup order:
        /// beatmap samples (only for custom sample sets, if enabled), then the user's skin, then the built-in default samples.
        /// </summary>
        private SampleSource? resolveSample(HitSampleInfo hs)
        {
            var names = hs.LookupNames.ToList();

            // 1. beatmap samples. (LegacyBeatmapSkin: must use the custom sample bank suffix if there is one, then falls back to the plain sample name.)
            if (hs.UseBeatmapSamples && preparer.BeatmapHitsounds)
            {
                IEnumerable<string> lookups = names.SelectMany(fallbackNames);
                if (!string.IsNullOrEmpty(hs.Suffix))
                    lookups = lookups.Where(n => n.EndsWith(hs.Suffix, StringComparison.Ordinal));
                lookups = lookups.Concat(new[] { hs.Name });

                var src = findInFiles(Session.BeatmapFiles, lookups);
                if (src != null) return src;
            }

            // 2. the user's skin (legacy skins never use custom sample banks, they ignore the suffix).
            if (Session.SkinFiles.Count > 0)
            {
                IEnumerable<string> lookups = names.SelectMany(fallbackNames);
                if (!string.IsNullOrEmpty(hs.Suffix))
                    lookups = lookups.Where(n => !n.EndsWith(hs.Suffix, StringComparison.Ordinal));
                lookups = lookups.Concat(new[] { hs.Name });

                var src = findInFiles(Session.SkinFiles, lookups);
                if (src != null) return src;
            }

            // 3. built-in resources.
            bool argon = activeSkinId.Equals(SkinInfoDefaults.ARGON, StringComparison.OrdinalIgnoreCase) || activeSkinId.Equals("9fc9cf5d-0f16-4c71-8256-98868321ac43", StringComparison.OrdinalIgnoreCase);

            foreach (string lookup in names)
            {
                var candidates = new List<string>();
                if (argon) candidates.Add(lookup.Replace("Gameplay/", "Gameplay/Argon/"));
                candidates.Add(lookup);

                foreach (string c in candidates)
                {
                    foreach (string ext in sample_extensions)
                    {
                        byte[]? data = Resources.Get($"Samples/{c}{ext}") ?? rulesetResources?.Get($"Samples/{c}{ext}");
                        if (data != null) return new SampleSource(null, data, ext);
                    }
                }
            }

            Logger.Log($"No sample found for {hs.Bank}-{hs.Name}{hs.Suffix}", LoggingTarget.Runtime, LogLevel.Debug);
            return null;
        }

        private static IEnumerable<string> fallbackNames(string name)
        {
            yield return name;
            yield return name.Split('/').Last();
        }

        private static SampleSource? findInFiles(Dictionary<string, string> files, IEnumerable<string> lookups)
        {
            foreach (string lookup in lookups)
            {
                foreach (string ext in sample_extensions)
                {
                    // files in skins / beatmaps are flat; the "Gameplay/" part of lazer's names was removed by the fallback names.
                    if (files.TryGetValue(lookup + ext, out string? path))
                        return new SampleSource(path, null, ext);
                }
            }

            return null;
        }

        #endregion

        private readonly record struct FrameInfo(long Index, double TrackTime, bool TrackRunning, double GameTime);

        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, FrameInfo> frameInfos = new System.Collections.Concurrent.ConcurrentDictionary<long, FrameInfo>();
        private long lastFrameIndex = long.MaxValue;
        private long lastCapturedIndex;
        private static readonly bool debugLog = Environment.GetEnvironmentVariable("OSU_RENDER_DEBUG") == "1";
        private bool dbgLoaded, dbgRunning;
        private readonly long dbgT0 = Environment.TickCount64;
        private FrameInfo lastInfo;

        /// <summary>
        /// Update thread, after every update frame: decides whether this frame is part of the video and snapshots everything the video needs to know about it
        /// (the draw thread may be a frame behind, so it must not look at the live game state).
        /// </summary>
        private void onUpdateFrameCompleted(long frame)
        {
            if (finishing || listed || player == null || System.Threading.Volatile.Read(ref lastFrameIndex) != long.MaxValue)
                return;

            try
            {
                if (!captureStarted)
                {
                    if (!captureArmed)
                        return;

                    captureStartFrame = frame;
                    captureStarted = true;
                    renderHost.PaceFrames = false;

                    if (Environment.GetEnvironmentVariable("OSU_RENDER_DEBUG") == "1")
                        Console.Error.WriteLine($"[dbg] capture starts at frame {frame}, gameplay time {player.GameplayTime:F1} ms, runStartFrame {runStartFrame}");
                    captureWall.Start();
                }

                double gameTime = player.GameplayTime;
                var track = Beatmap.Value.Track;
                frameInfos[frame] = new FrameInfo(frame, track.CurrentTime, track.IsRunning, gameTime);

                // end conditions
                long count = frame - captureStartFrame + 1;
                bool last = false;

                if (options.DurationLimit != null && count >= options.DurationLimit.Value * options.Fps)
                    last = true;
                else
                {
                    var state = player.GameplayState;

                    if (endAtFrame == null && (state.HasPassed || state.HasFailed || state.HasQuit))
                    {
                        double tail = state.HasFailed ? 3.5 : 2.0;
                        endAtFrame = count + (long)(tail * options.Fps);
                    }

                    if (endAtFrame != null && count >= endAtFrame)
                        last = true;
                    else if (gameTime > hardEndGameTime)
                        last = true;
                }

                if (last)
                    System.Threading.Volatile.Write(ref lastFrameIndex, frame);
            }
            catch (Exception e)
            {
                fail(e);
            }
        }

        /// <summary>Draw thread, right before a frame is presented.</summary>
        private void onFrameRendered()
        {
            if (finishing || listed || player == null || !captureStarted)
                return;

            try
            {
                long index = renderHost.Pipelined ? renderHost.DrawnFrame : renderHost.Clock.FrameIndex;

                if (index < captureStartFrame)
                    return;

                if (encoder == null)
                {
                    startCapture();
                    lastCapturedIndex = captureStartFrame - 1;
                }

                // a frame which was not drawn (or a stale marker) becomes a duplicate of the next drawn one.
                if (index <= lastCapturedIndex)
                    index = lastCapturedIndex + 1;

                int repeat = (int)(index - lastCapturedIndex);
                var fr = encoder!;

                if (readback != null)
                    readback.Request(repeat);
                else
                    captureSync(fr, repeat);

                for (long i = lastCapturedIndex + 1; i <= index; i++)
                {
                    if (frameInfos.TryRemove(i, out var info))
                        lastInfo = info;

                    Session.FrameTrackTimes.Add(lastInfo.TrackTime);
                    Session.FrameTrackRunning.Add(lastInfo.TrackRunning);
                }

                lastCapturedIndex = index;
                afterCapture(repeat, lastInfo.GameTime);

                if (index >= System.Threading.Volatile.Read(ref lastFrameIndex))
                    finish();
            }
            catch (Exception e)
            {
                fail(e);
            }
        }

        private void startCapture()
        {
            Profiler.Reset();
            captureWall.Restart();

            string tmp = options.TempDirectory;
            Directory.CreateDirectory(tmp);
            Session.VideoOnlyPath = Path.Combine(tmp, "video.mp4");
            // GPU side NV12 conversion + asynchronous readback (Metal); everything else falls back to the stock synchronous screenshot.
            bool gpuPath = wantGpuPath() && MetalPacing.OffscreenActive;

            encoder = new VideoEncoder(options, Session.VideoOnlyPath, gpuPath ? "nv12" : "rgba");

            if (gpuPath)
                readback = new AsyncReadback(renderHost.CaptureRenderer!, encoder, options.RenderWidth, options.RenderHeight);

            Console.WriteLine("Gameplay started, capturing frames...");
        }

        private bool wantGpuPath() => Environment.GetEnvironmentVariable("OSU_RENDER_SYNC_READBACK") != "1"
                                      && Environment.GetEnvironmentVariable("OSU_RENDER_PRESENT") != "1"
                                      && renderHost.CaptureRenderer != null
                                      && options.RenderWidth == options.Width && options.RenderHeight == options.Height
                                      && AsyncReadback.IsSupported(renderHost.CaptureRenderer, options.RenderWidth, options.RenderHeight);

        private SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> readTimed()
        {
            using (Profiler.Measure("readback"))
                return renderHost.ReadBackbuffer();
        }

        private void captureSync(VideoEncoder fr, int repeat)
        {
            byte[] buf = fr.Rent();

            using (var img = readTimed())
            {
                var image = img;
                if (image.Width != options.RenderWidth || image.Height != options.RenderHeight)
                    throw new RenderException($"Backbuffer size changed during rendering ({image.Width}x{image.Height}).");

                if (image.DangerousTryGetSinglePixelMemory(out var mem))
                    System.Runtime.InteropServices.MemoryMarshal.AsBytes(mem.Span).CopyTo(buf);
                else
                {
                    int rowBytes = image.Width * 4;
                    byte[] target = buf;
                    image.ProcessPixelRows(acc =>
                    {
                        for (int y = 0; y < acc.Height; y++)
                            System.Runtime.InteropServices.MemoryMarshal.AsBytes(acc.GetRowSpan(y)).CopyTo(target.AsSpan(y * rowBytes, rowBytes));
                    });
                }
            }

            using (Profiler.Measure("submit"))
                fr.Submit(buf, repeat);
        }

        private void afterCapture(int repeat, double gameTime)
        {
            captured += repeat;

            if (captured >= Math.Max(nextReport, options.Fps))
            {
                nextReport = captured - captured % options.Fps + options.Fps;
                double elapsed = Math.Max(0.001, captureWall.Elapsed.TotalSeconds);
                double speed = captured / (double)options.Fps / elapsed;
                Console.Write($"\r  {captured / options.Fps}s video, game time {gameTime / 1000:F1}s, {captured / elapsed:F1} fps (x{speed:F2} realtime)   ");
            }
        }

        private long nextReport;

        private void finish()
        {
            if (finishing) return;

            finishing = true;
            Console.WriteLine();
            Console.WriteLine($"Captured {captured} frames, finishing video...");
            Profiler.Report(captured);
            if (Profiler.Enabled) Console.WriteLine($"  wall per frame      {captureWall.Elapsed.TotalMilliseconds / Math.Max(1, captured),7:F2} ms");

            try
            {
                readback?.Drain();
                encoder!.Complete();
                Session.Completed = true;
            }
            catch (Exception e)
            {
                Session.Error = e;
            }

            renderHost.OpenGates();
            Schedule(() => renderHost.Exit());
        }

        private void fail(Exception e)
        {
            if (finishing) return;

            finishing = true;
            Session.Error = e;

            try
            {
                readback?.Dispose();
                encoder?.Dispose();
            }
            catch
            {
            }

            renderHost.OpenGates();
            Schedule(() => renderHost.Exit());
        }

        protected override void Dispose(bool isDisposing)
        {
            WorkingBeatmap.TrackOverrideFactory = null;
            base.Dispose(isDisposing);
        }
    }

    public class RenderException : Exception
    {
        public RenderException(string message)
            : base(message)
        {
        }
    }

    internal static class SkinInfoDefaults
    {
        public const string ARGON = "cffa69de-b3e3-4dee-8563-3c4f425c05d0";
    }
}
