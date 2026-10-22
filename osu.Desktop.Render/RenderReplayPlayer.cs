using System;
using System.Linq;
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

        protected override void Update()
        {
            base.Update();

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

        public bool GameplayRunning => LoadedBeatmapSuccessfully && GameplayClockContainer.IsRunning;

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
