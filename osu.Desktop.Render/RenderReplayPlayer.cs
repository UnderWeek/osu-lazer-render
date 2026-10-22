using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Graphics;
using osu.Framework.Testing;
using osu.Game.Screens.Play.HUD;
using osu.Game.Screens.Play.HUD.ClicksPerSecond;
using osu.Game.Screens.Play.HUD.HitErrorMeters;
using osu.Game.Screens.Play.HUD.JudgementCounter;
using osu.Game.Skinning;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Rulesets.Osu.UI.Cursor;
using osu.Game.Rulesets.Judgements;
using osu.Game.Scoring;
using osu.Game.Screens.Play;

namespace osu.Desktop.Render
{
    /// <summary>
    /// A <see cref="ReplayPlayer"/> without any of the interactive replay chrome, which never pauses on focus loss
    /// and reports judgements so that hit sounds can be reconstructed offline.
    /// </summary>
    public partial class RenderReplayPlayer : ReplayPlayer
    {
        private readonly Action<JudgementResult> onJudgement;
        private readonly bool showHealth;
        private readonly bool skipIntro;
        private readonly CursorEffectsConfig? cursorEffects;
        private bool introSkipped;

        /// <summary>True while an intro skip was requested but has not been performed yet.</summary>
        public bool SkipPending => skipIntro && !introSkipped;

        /// <summary>Effective render settings; the per-element HUD toggles (Show*) and ShowJudgements are read from here.</summary>
        public IReadOnlyDictionary<string, string>? HudSettings { get; set; }

        // setting key -> which drawables it hides (base types, so every skin works)
        private static readonly (string Key, Func<Drawable, bool> Match)[] hud_elements =
        {
            ("ShowScoreCounter", d => d is GameplayScoreCounter),
            ("ShowAccuracyCounter", d => d is GameplayAccuracyCounter),
            ("ShowComboCounter", d => d is ComboCounter || d is LegacyDefaultComboCounter),
            ("ShowPerformanceCounter", d => d is PerformancePointsCounter),
            ("ShowHitErrorMeter", d => d is HitErrorMeter),
            ("ShowSongProgress", d => d is SongProgress),
            ("ShowModDisplay", d => d is SkinnableModDisplay),
            ("ShowJudgementCounter", d => d is JudgementCounterDisplay),
            ("ShowBpmCounter", d => d is BPMCounter),
            ("ShowClicksPerSecond", d => d is ClicksPerSecondCounter),
            ("ShowPlayerAvatar", d => d is PlayerAvatar || d is PlayerFlag),
            ("ShowUnstableRate", d => d is UnstableRateCounter),
        };

        private readonly HashSet<Drawable> hooked = new HashSet<Drawable>();
        private int scanFrame;

        private static void forceHidden(Drawable d) => d.Alpha = 0;

        private void hook(Drawable d)
        {
            // OnUpdate runs after the drawable's own Update and transforms, so skin animations cannot bring it back
            if (hooked.Add(d))
                d.OnUpdate += forceHidden;
        }

        private void hideConfiguredElements()
        {
            if (HudSettings == null || scanFrame++ % 5 != 0)
                return;

            var hiddenMatchers = hud_elements.Where(e => HudSettings.TryGetValue(e.Key, out string? v) && v == "false").Select(e => e.Match).ToList();

            if (hiddenMatchers.Count > 0)
            {
                foreach (var d in HUDOverlay.ChildrenOfType<Drawable>())
                {
                    if (hiddenMatchers.Any(m => m(d)))
                        hook(d);
                }
            }

            if (HudSettings.TryGetValue("ShowJudgements", out string? sj) && sj == "false")
            {
                foreach (var j in DrawableRuleset.Playfield.ChildrenOfType<osu.Game.Rulesets.Judgements.DrawableJudgement>())
                {
                    // the judgement text / image only; the hit lighting is a separate child
                    foreach (var body in j.ChildrenOfType<SkinnableDrawable>())
                    {
                        if (body.GetType() == typeof(SkinnableDrawable) && body.Parent == j)
                            hook(body);
                    }
                }
            }
        }

        protected override void Update()
        {
            base.Update();

            if (LoadedBeatmapSuccessfully)
                hideConfiguredElements();

            // Perform the skip exactly as the skip button would (lands ~1s before the first object); does nothing when there is no intro to skip.
            // The skip overlay itself stays expired (AllowSkipping = false) so no button is ever visible.
            if (SkipPending && GameplayRunning)
            {
                PerformIntroSkip(true);
                introSkipped = true;
            }
        }
        private readonly osu.Framework.Timing.IClock deterministicClock;

        protected override bool PauseOnFocusLost => false;

        public bool GameplayRunning => LoadedBeatmapSuccessfully && GameplayClockContainer?.IsRunning == true;

        public double GameplayTime => GameplayClockContainer.CurrentTime;

        public RenderReplayPlayer(Score score, osu.Framework.Timing.IClock deterministicClock, Action<JudgementResult> onJudgement, bool showLeaderboard, bool showHealth, bool skipIntro, CursorEffectsConfig? cursorEffects = null)
            : base(score, new PlayerConfiguration
            {
                AllowPause = false,
                AllowRestart = false,
                AllowSkipping = false,
                ShowResults = false,
                AllowUserInteraction = false,
            })
        {
            this.onJudgement = onJudgement;
            this.showHealth = showHealth;
            this.skipIntro = skipIntro;
            this.cursorEffects = cursorEffects;
            Configuration.ShowLeaderboard = showLeaderboard;
            this.deterministicClock = deterministicClock;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            if (!LoadedBeatmapSuccessfully)
                return;

            var clock = ClockPatcher.FindClock(GameplayClockContainer) ?? throw new InvalidOperationException("Gameplay clock not found");
            ClockPatcher.Patch(clock, deterministicClock);

            ScoreProcessor.NewJudgement += r => onJudgement(r);

            // the replay seek / playback chrome is not part of a normal recording.
            ReplayOverlay.Alpha = 0;

            HUDOverlay.ShowHealthBar.Value = showHealth;

            // skin independent cursor effects: osu!standard only, and only when something is enabled
            if (cursorEffects is { Any: true } && DrawableRuleset is DrawableOsuRuleset osuRuleset)
            {
                AddInternal(new CursorEffectsLayer(cursorEffects,
                    () => (osuRuleset.Playfield as OsuPlayfield)?.Cursor as OsuCursorContainer,
                    () => osuRuleset.KeyBindingInputManager.PressedActions.Count(a => a == OsuAction.LeftButton || a == OsuAction.RightButton),
                    () => osuRuleset.KeyBindingInputManager.CurrentState.Mouse.Position,
                    () => GameplayRunning,
                    () => GameplayTime));
            }
        }
    }
}
