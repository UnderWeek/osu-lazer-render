using System;
using System.Linq;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Testing;
using osu.Framework.Utils;
using osu.Game.Graphics.Containers;
using osu.Game.Rulesets.Osu.UI;
using osu.Game.Screens;
using osu.Game.Screens.Backgrounds;
using osuTK;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Re-creates osu!'s <see cref="ParallaxContainer"/> background movement, but driven by the replay cursor instead of the (absent) mouse.
    /// The stock container inside <see cref="OsuScreenStack"/> is switched off and the background stack is moved / scaled directly.
    /// Same maths as osu!: offset = damped(cursor - centre) * halfSize * amount, scale = 1 + amount (edges never show),
    /// smoothed with a time-based exponential so the result is identical at any fps.
    /// Only osu!standard is supported, as the cursor position is meaningless in the other rulesets.
    /// </summary>
    public partial class BackgroundParallaxDriver : Drawable
    {
        /// <summary>The amount osu! uses for a setting of 1 (the menu strength); gameplay uses 0.1 of it.</summary>
        private const float menu_amount = ParallaxContainer.DEFAULT_PARALLAX_AMOUNT;

        /// <summary>Half-life of the smoothing in ms; matches osu!'s 100ms OutQuint at 60 fps (~60% of the distance per frame).</summary>
        private const double half_life = 12;

        private readonly OsuScreenStack screenStack;
        private readonly float amount;
        private BackgroundScreenStack? backgroundStack;
        private DrawableOsuRuleset? osuRuleset;
        private Vector2 offset;

        public BackgroundParallaxDriver(OsuScreenStack screenStack, float strength)
        {
            this.screenStack = screenStack;
            amount = menu_amount * Math.Clamp(strength, 0, 1);
        }

        protected override void Update()
        {
            base.Update();

            if (backgroundStack == null)
            {
                backgroundStack = screenStack.ChildrenOfType<BackgroundScreenStack>().FirstOrDefault();

                if (backgroundStack == null)
                    return;

                backgroundStack.Anchor = Anchor.Centre;
                backgroundStack.Origin = Anchor.Centre;
            }

            // keep the stock mouse driven container neutral (it is re-armed whenever a screen is pushed).
            foreach (var stock in screenStack.ChildrenOfType<ParallaxContainer>())
                stock.ParallaxAmount = 0;

            Vector2 target = Vector2.Zero;

            if (screenStack.CurrentScreen is RenderReplayPlayer { GameplayRunning: true } player && backgroundStack.Parent != null && (osuRuleset ??= player.ChildrenOfType<DrawableOsuRuleset>().FirstOrDefault()) != null)
            {
                var parent = backgroundStack.Parent;
                Vector2 half = parent.DrawSize / 2;
                Vector2 rel = parent.ToLocalSpace(osuRuleset.KeyBindingInputManager.CurrentState.Mouse.Position) - half;

                // identical to ParallaxContainer: strongly compress large distances
                const float base_factor = 0.999f;
                rel.X = (float)(Math.Sign(rel.X) * Interpolation.Damp(0, 1, base_factor, Math.Abs(rel.X)));
                rel.Y = (float)(Math.Sign(rel.Y) * Interpolation.Damp(0, 1, base_factor, Math.Abs(rel.Y)));

                target = rel * half * amount;
            }

            double elapsed = Math.Clamp(Clock.ElapsedFrameTime, 0, 1000);
            offset = new Vector2(
                (float)Interpolation.DampContinuously(offset.X, target.X, half_life, elapsed),
                (float)Interpolation.DampContinuously(offset.Y, target.Y, half_life, elapsed));

            backgroundStack.Position = offset;
            backgroundStack.Scale = new Vector2(1 + amount);
        }
    }
}
