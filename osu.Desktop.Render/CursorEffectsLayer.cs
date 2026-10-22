using System;
using System.Collections.Generic;
using System.Globalization;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Shaders;
using osu.Framework.Graphics.Textures;
using osu.Framework.Testing;
using System.Linq;
using osu.Framework.Graphics.Colour;
using osu.Game.Rulesets.Osu.UI.Cursor;
using osuTK;
using osuTK.Graphics;
using SixLabors.ImageSharp.PixelFormats;

namespace osu.Desktop.Render
{
    public enum CursorTrailStyle
    {
        Skin,
        Rainbow,
        Color,
    }

    /// <summary>Parsed cursor effect settings. All pixel sizes are in output video pixels.</summary>
    public class CursorEffectsConfig
    {
        public CursorTrailStyle TrailStyle;
        public double TrailLengthMs;
        public float TrailSize;
        public Color4 TrailColor;
        public bool Glow;
        public Color4 GlowColor;
        public float GlowSize;
        public bool Ripple;
        public bool Pulse;
        public int VideoWidth;

        public bool Any => TrailStyle != CursorTrailStyle.Skin || Glow || Ripple || Pulse;

        public static CursorEffectsConfig FromSettings(IReadOnlyDictionary<string, string> s, int videoWidth)
        {
            float f(string k) => float.Parse(s[k], CultureInfo.InvariantCulture);
            bool b(string k) => s[k] == "true";

            return new CursorEffectsConfig
            {
                TrailStyle = Enum.Parse<CursorTrailStyle>(s["CursorTrailStyle"], true),
                TrailLengthMs = f("CursorTrailLength"),
                TrailSize = f("CursorTrailSize"),
                TrailColor = parseColour(s["CursorTrailColor"]),
                Glow = b("CursorGlow"),
                GlowColor = parseColour(s["CursorGlowColor"]),
                GlowSize = f("CursorGlowSize"),
                Ripple = b("CursorClickRipple"),
                Pulse = b("CursorClickPulse"),
                VideoWidth = videoWidth,
            };
        }

        private static Color4 parseColour(string hex)
        {
            int v = int.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new Color4((byte)(v >> 16 & 255), (byte)(v >> 8 & 255), (byte)(v & 255), 255);
        }
    }

    /// <summary>
    /// A full-screen additive layer drawn above the playfield with skin independent cursor effects.
    /// Everything is driven by the (deterministic) drawable clock; all state is kept in bounded lists
    /// whose old entries are removed every frame, and drawn as a single batch of textured quads.
    /// </summary>
    public partial class CursorEffectsLayer : Drawable, ITexturedShaderDrawable
    {
        private const int max_prims = 6000;
        private const double pulse_ms = 150;
        private const double ripple_ms = 400;

        private enum Kind
        {
            Dot,
            Glow,
            Ring,
        }

        private struct Prim
        {
            public Vector2 Position;
            public float Radius;
            public Color4 Colour; // alpha is the opacity
            public Kind Kind;
        }

        private struct Dot
        {
            public Vector2 Position;
            public double Time;
        }

        private struct Ripple
        {
            public Vector2 Position;
            public double Time;
            public Color4 Colour;
        }

        public IShader TextureShader { get; private set; } = null!;

        private readonly CursorEffectsConfig config;
        private readonly Func<OsuCursorContainer?> findCursor;
        private readonly Func<int> pressedCount;
        private readonly Func<Vector2> screenPosition;
        private readonly Func<bool> isRunning;
        private readonly Func<double> gameplayTime;

        private readonly List<Dot> dots = new List<Dot>();
        private readonly List<Ripple> ripples = new List<Ripple>();
        private readonly Prim[] prims = new Prim[max_prims];
        private int primCount;

        private OsuCursorContainer? cursorContainer;
        private CursorTrail? skinTrail;
        private Vector2? lastPosition;
        private double lastTime;
        private double lastGameTime = double.NaN;
        private int lastPressed;
        private double pulseStart = double.NegativeInfinity;
        private float unit = 1;
        private Vector2? trailAnchor;
        private double trailAnchorTime;

        private Texture dotTexture = null!;
        private Texture glowTexture = null!;
        private Texture ringTexture = null!;

        public CursorEffectsLayer(CursorEffectsConfig config, Func<OsuCursorContainer?> findCursor, Func<int> pressedCount, Func<Vector2> screenPosition, Func<bool> isRunning, Func<double> gameplayTime)
        {
            this.config = config;
            this.findCursor = findCursor;
            this.pressedCount = pressedCount;
            this.screenPosition = screenPosition;
            this.isRunning = isRunning;
            this.gameplayTime = gameplayTime;

            RelativeSizeAxes = Axes.Both;
            Blending = BlendingParameters.Additive;
        }

        [BackgroundDependencyLoader]
        private void load(IRenderer renderer, ShaderManager shaders)
        {
            TextureShader = shaders.Load(VertexShaderDescriptor.TEXTURE_2, FragmentShaderDescriptor.TEXTURE);

            dotTexture = makeTexture(renderer, 64, r => smoothstep(1f, 0.1f, r));
            glowTexture = makeTexture(renderer, 128, r => MathF.Max(0, 1 - r));
            ringTexture = makeTexture(renderer, 256, r =>
            {
                const float centre = 0.9f, half = 0.11f;
                return smoothstep(half, half * 0.2f, MathF.Abs(r - centre));
            });
        }

        private static float smoothstep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3 - 2 * t);
        }

        private static Texture makeTexture(IRenderer renderer, int size, Func<float, float> alphaAtRadius)
        {
            var image = new SixLabors.ImageSharp.Image<Rgba32>(size, size);

            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2 - 1, dy = (y + 0.5f) / size * 2 - 1;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                byte a = (byte)Math.Clamp(MathF.Pow(Math.Clamp(alphaAtRadius(r), 0f, 1f), 0.45f) * 255f + 0.5f, 0, 255);
                image[x, y] = new Rgba32(255, 255, 255, a);
            }

            var tex = renderer.CreateTexture(size, size, false);
            tex.SetData(new TextureUpload(image));
            return tex;
        }

        private static Color4 hue(double h, float alpha)
        {
            h -= Math.Floor(h);
            double x = h * 6;
            int i = (int)x;
            float f = (float)(x - i);
            const float s = 0.85f;
            float p = 1 - s, q = 1 - s * f, t = 1 - s * (1 - f);

            return i switch
            {
                0 => new Color4(1, t, p, alpha),
                1 => new Color4(q, 1, p, alpha),
                2 => new Color4(p, 1, t, alpha),
                3 => new Color4(p, q, 1, alpha),
                4 => new Color4(t, p, 1, alpha),
                _ => new Color4(1, p, q, alpha),
            };
        }

        private Color4 trailColour(double time) => config.TrailStyle switch
        {
            CursorTrailStyle.Rainbow => hue(time / 1500.0, 1),
            CursorTrailStyle.Color => config.TrailColor,
            _ => Color4.White,
        };

        private void add(Vector2 pos, float radius, Color4 colour, float alpha, Kind kind)
        {
            if (primCount >= max_prims || alpha <= 0.002f || radius <= 0.05f)
                return;

            prims[primCount++] = new Prim { Position = pos, Radius = radius, Colour = new Color4(colour.R, colour.G, colour.B, alpha), Kind = kind };
        }

        protected override void Update()
        {
            base.Update();

            Invalidate(Invalidation.DrawNode); // the draw node only re-reads the state when invalidated
            primCount = 0;
            double now = Time.Current;
            unit = DrawWidth / Math.Max(1, config.VideoWidth); // output pixels -> drawable units

            if (cursorContainer == null || cursorContainer.Parent == null && !cursorContainer.IsLoaded)
                cursorContainer = findCursor();

            if (cursorContainer == null || !isRunning())
            {
                lastPosition = null;
                trailAnchor = null;
                return;
            }

            if (config.TrailStyle != CursorTrailStyle.Skin)
                hideSkinTrail();

            var cursor = cursorContainer.ActiveCursor;
            if (cursor?.Parent == null || !cursor.IsLoaded)
                return;

            Vector2 pos = ToLocalSpace(screenPosition());

            // a seek (intro skip) breaks continuity: forget the old trail instead of drawing a streak across the screen
            double gameTime = gameplayTime();
            bool jumped = !double.IsNaN(lastGameTime) && Math.Abs(gameTime - lastGameTime) > 250;
            lastGameTime = gameTime;

            if (jumped)
            {
                dots.Clear();
                ripples.Clear();
                lastPosition = null;
                trailAnchor = null;
                lastPressed = pressedCount();
            }

            if (config.TrailStyle != CursorTrailStyle.Skin)
                updateTrail(pos, now);

            int pressed = pressedCount();

            if (pressed > lastPressed)
            {
                if (config.Ripple)
                    ripples.Add(new Ripple { Position = pos, Time = now, Colour = trailColour(now) });
                if (config.Pulse)
                    pulseStart = now;
            }

            lastPressed = pressed;
            lastPosition = pos;
            lastTime = now;

            drawTrail(now);
            drawGlow(pos, now);
            drawRipples(now);
        }

        private void hideSkinTrail()
        {
            if (skinTrail == null || skinTrail.Parent == null || !skinTrail.IsAlive)
                skinTrail = cursorContainer!.ChildrenOfType<CursorTrail>().FirstOrDefault();

            if (skinTrail != null)
                skinTrail.Alpha = 0;
        }

        private void updateTrail(Vector2 pos, double now)
        {
            float spacing = Math.Max(config.TrailSize * unit * 0.12f, 1f);

            if (trailAnchor is not Vector2 from)
            {
                trailAnchor = pos;
                trailAnchorTime = now;
                dots.Add(new Dot { Position = pos, Time = now });
                return;
            }

            Vector2 delta = pos - from;
            float dist = delta.Length;

            // at most ~300 dots per frame so that an extreme flick stays cheap (dots still overlap: spacing < radius)
            spacing = Math.Max(spacing, dist / 300f);

            if (dist < spacing)
            {
                // the anchor stays put so slow movement accumulates distance; while standing still its time follows along
                if (dist < 0.01f) trailAnchorTime = now;
                return;
            }

            int n = (int)(dist / spacing);

            for (int i = 1; i <= n; i++)
            {
                float t = i * spacing / dist;
                // interpolate time too (from the moment the anchor was left), so the dot age depends on the movement and not on the frame rate
                dots.Add(new Dot { Position = from + delta * t, Time = trailAnchorTime + (now - trailAnchorTime) * t });
            }

            trailAnchor = from + delta * (n * spacing / dist);
            trailAnchorTime = dots[^1].Time;
        }

        private void drawTrail(double now)
        {
            int expired = 0;

            while (expired < dots.Count && now - dots[expired].Time >= config.TrailLengthMs)
                expired++;

            if (expired > 0)
                dots.RemoveRange(0, expired);

            if (config.TrailStyle == CursorTrailStyle.Skin)
            {
                dots.Clear();
                return;
            }

            float baseRadius = config.TrailSize * unit / 2;
            const float alpha = 0.5f;

            foreach (var d in dots)
            {
                float p = (float)((now - d.Time) / config.TrailLengthMs);
                float life = 1 - p;
                add(d.Position, baseRadius * (0.15f + 0.85f * MathF.Pow(life, 0.7f)), trailColour(d.Time), alpha * MathF.Pow(life, 1.2f), Kind.Dot);
            }

            // the head of the trail is the last dot; the cursor itself is drawn by the skin
        }

        private void drawGlow(Vector2 pos, double now)
        {
            float pulse = 0, scale = 1;

            if (config.Pulse)
            {
                float p = (float)Math.Clamp((now - pulseStart) / pulse_ms, 0, 1);
                pulse = (1 - p) * (1 - p); // 1 on the press, eased back to 0
                scale = 1 + 0.3f * pulse;
            }

            // without CursorGlow the pulse only flashes the halo for the 150 ms
            float strength = config.Glow ? 1 : pulse;
            if (!config.Glow && !config.Pulse)
                return;

            var colour = config.GlowColor;
            add(pos, config.GlowSize * unit / 2 * scale, colour, 1.0f * strength, Kind.Glow);
        }

        private void drawRipples(double now)
        {
            int expired = 0;

            while (expired < ripples.Count && now - ripples[expired].Time >= ripple_ms)
                expired++;

            if (expired > 0)
                ripples.RemoveRange(0, expired);

            foreach (var r in ripples)
            {
                float p = (float)((now - r.Time) / ripple_ms);
                float ease = 1 - MathF.Pow(1 - p, 4); // out quart
                float radius = (20 + 100 * ease) * unit;
                add(r.Position, radius, r.Colour, 0.9f * (1 - p) * (1 - p * 0.5f), Kind.Ring);
            }
        }

        protected override DrawNode CreateDrawNode() => new EffectsDrawNode(this);

        private class EffectsDrawNode : TexturedShaderDrawNode
        {
            private new CursorEffectsLayer Source => (CursorEffectsLayer)base.Source;

            private readonly Prim[] prims = new Prim[max_prims];
            private int count;
            private Texture dot = null!, glow = null!, ring = null!;

            public EffectsDrawNode(CursorEffectsLayer source)
                : base(source)
            {
            }

            public override void ApplyState()
            {
                base.ApplyState();

                count = Source.primCount;
                Array.Copy(Source.prims, prims, count);
                dot = Source.dotTexture;
                glow = Source.glowTexture;
                ring = Source.ringTexture;
            }

            protected override void Draw(IRenderer renderer)
            {
                base.Draw(renderer);

                if (count == 0)
                    return;

                BindTextureShader(renderer);

                for (int i = 0; i < count; i++)
                {
                    var p = prims[i];
                    var texture = p.Kind switch
                    {
                        Kind.Glow => glow,
                        Kind.Ring => ring,
                        _ => dot,
                    };

                    var rect = new osu.Framework.Graphics.Primitives.RectangleF(p.Position.X - p.Radius, p.Position.Y - p.Radius, p.Radius * 2, p.Radius * 2);
                    var quad = new Quad(
                        Vector2Extensions.Transform(rect.TopLeft, DrawInfo.Matrix),
                        Vector2Extensions.Transform(rect.TopRight, DrawInfo.Matrix),
                        Vector2Extensions.Transform(rect.BottomLeft, DrawInfo.Matrix),
                        Vector2Extensions.Transform(rect.BottomRight, DrawInfo.Matrix));

                    renderer.DrawQuad(texture, quad, new ColourInfo { TopLeft = p.Colour, TopRight = p.Colour, BottomLeft = p.Colour, BottomRight = p.Colour });
                }

                UnbindTextureShader(renderer);
            }
        }
    }
}
