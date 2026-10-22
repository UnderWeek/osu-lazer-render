using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using osu.Framework;
using osu.Framework.Configuration;
using osu.Framework.Development;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Textures;
using osu.Framework.Input;
using osu.Framework.Input.Handlers;
using osu.Framework.IO.Stores;
using osu.Framework.Logging;
using osu.Framework.Platform;
using osu.Framework.Platform.MacOS;
using osu.Framework.Timing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Size = System.Drawing.Size;

namespace osu.Desktop.Render
{
    /// <summary>
    /// A macOS desktop host which runs the game in a fully deterministic, frame-stepped manner:
    /// every update/draw pair advances all game clocks by exactly 1/fps, no matter how long it took in real time.
    /// No input handlers are created, no IPC is bound, the audio device is "No sound".
    /// </summary>
    public class RenderGameHost : DesktopGameHost
    {
        public readonly FrameClock Clock;

        private FramedClock? sceneClock;

        private readonly RenderOptions options;

        /// <summary>
        /// Invoked on the draw thread (which is the main thread in single-thread mode) when a frame has been completely rendered, right before it is presented.
        /// </summary>
        public event Action? FrameRendered;

        protected override IFrameBasedClock SceneGraphClock => sceneClock ?? base.SceneGraphClock;

        public RenderGameHost(string gameName, HostOptions hostOptions, RenderOptions options)
            : base(gameName, hostOptions)
        {
            this.options = options;
            Clock = new FrameClock(options.Fps);

            // DecouplingFramedClock (used by the gameplay clock) takes DebugUtils.RealtimeClock as its real-time reference.
            // This needs to be assigned before any such clock is constructed.
            var prop = typeof(DebugUtils).GetProperty("RealtimeClock", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                       ?? throw new InvalidOperationException("DebugUtils.RealtimeClock not found");
            prop.SetValue(null, Clock);

            sceneClock = new FramedClock(Clock);
        }

        protected override void SetupForRun()
        {
            base.SetupForRun();

            // unlimited, we step time ourselves.
            MaximumInactiveHz = 0;
            MaximumUpdateHz = 0;
            MaximumDrawHz = 0;
        }

        protected override void SetupConfig(IDictionary<FrameworkSetting, object> defaultOverrides)
        {
            defaultOverrides[FrameworkSetting.AudioDevice] = "No sound";
            defaultOverrides[FrameworkSetting.ExecutionMode] = executionMode;
            defaultOverrides[FrameworkSetting.WindowMode] = WindowMode.Windowed;
            defaultOverrides[FrameworkSetting.FrameSync] = FrameSync.Unlimited;

            base.SetupConfig(defaultOverrides);

            // this storage is exclusively ours, so we can force values.
            Config.SetValue(FrameworkSetting.AudioDevice, "No sound");
            Config.SetValue(FrameworkSetting.VolumeUniversal, 0.0);
            Config.SetValue(FrameworkSetting.ExecutionMode, executionMode);
            Config.SetValue(FrameworkSetting.WindowMode, WindowMode.Windowed);
            Config.SetValue(FrameworkSetting.FrameSync, FrameSync.Unlimited);
            // the exact size is corrected by the game once the display scale (retina) is known.
            Config.SetValue(FrameworkSetting.WindowedSize, new Size(Math.Max(options.Width / 2, 640), Math.Max(options.Height / 2, 480)));

            if (options.Renderer != null)
            {
                RendererType type = options.Renderer.ToLowerInvariant() switch
                {
                    "opengl" => RendererType.OpenGL,
                    "metal" => RendererType.Metal,
                    _ => RendererType.Automatic
                };
                Config.SetValue(FrameworkSetting.Renderer, type);
            }
        }

        protected override IWindow CreateWindow(GraphicsSurfaceType preferredSurface)
        {
            string typeName = FrameworkEnvironment.UseSDL3 ? "osu.Framework.Platform.MacOS.SDL3MacOSWindow" : "osu.Framework.Platform.MacOS.SDL2MacOSWindow";
            var type = typeof(MacOSGameHost).Assembly.GetType(typeName) ?? throw new InvalidOperationException($"{typeName} not found");
            var window = (IWindow)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { preferredSurface, Options.FriendlyGameName }, null)!;

            if (!options.ShowWindow)
            {
                // The window is created hidden and is made visible on the first draw. Never let that happen:
                // a window that is never shown can never steal focus or appear on screen.
                var field = window.GetType().BaseType!.GetField("firstDraw", BindingFlags.Instance | BindingFlags.NonPublic)
                            ?? window.GetType().BaseType!.BaseType!.GetField("firstDraw", BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null)
                    Logger.Log("Could not find firstDraw field, window may be shown!", LoggingTarget.Runtime, LogLevel.Error);
                else
                    field.SetValue(window, false);
            }

            return window;
        }

        protected override Clipboard CreateClipboard() => new MacOSClipboard();

        protected override ReadableKeyCombinationProvider CreateReadableKeyCombinationProvider() => new MacOSReadableKeyCombinationProvider();

        public override IResourceStore<TextureUpload> CreateTextureLoaderStore(IResourceStore<byte[]> underlyingStore)
        {
            var type = typeof(MacOSGameHost).Assembly.GetType("osu.Framework.Platform.MacOS.MacOSTextureLoaderStore");

            if (type != null)
                return (IResourceStore<TextureUpload>)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { underlyingStore }, null)!;

            return base.CreateTextureLoaderStore(underlyingStore);
        }

        // no input of any kind is accepted.
        protected override IEnumerable<InputHandler> CreateAvailableInputHandlers() => Array.Empty<InputHandler>();

        public override bool OpenFileExternally(string filename) => false;

        public override bool PresentFileExternally(string filename) => false;

        public override void OpenUrlExternally(string url)
        {
        }

        // Update and draw run on their own threads (as in the regular game) but in lock step: the update thread may build frame N+1 while the draw thread
        // is still drawing frame N, never further ahead. Every frame is drawn exactly once, so the output stays deterministic.
        private static readonly ExecutionMode executionMode = Environment.GetEnvironmentVariable("OSU_RENDER_PIPELINE") == "1" ? ExecutionMode.MultiThreaded : ExecutionMode.SingleThread;

        public bool Pipelined => executionMode == ExecutionMode.MultiThreaded;

        private readonly SemaphoreSlim updateGate = new SemaphoreSlim(1, int.MaxValue);
        private readonly SemaphoreSlim drawGate = new SemaphoreSlim(0, int.MaxValue);
        private volatile bool gatesOpen;
        private static readonly bool debug = Environment.GetEnvironmentVariable("OSU_RENDER_DEBUG") == "1";
        private long drawSequence;

        /// <summary>Invoked on the update thread after every completed update frame, with the frame index.</summary>
        public event Action<long>? UpdateFrameCompleted;

        /// <summary>The update frame which the draw thread is drawing right now (set by <see cref="FrameMarker"/>).</summary>
        public long DrawnFrame;

        /// <summary>Stops the lock step (used when rendering ends so that neither thread can block forever).</summary>
        public void OpenGates()
        {
            gatesOpen = true;
            updateGate.Release(1000);
            drawGate.Release(1000);
        }

        private bool waitGate(SemaphoreSlim gate)
        {
            while (!gatesOpen)
            {
                if (gate.Wait(20))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// While the game starts up (assets and the player load on background threads in real time) frames are paced to about 60 per second.
        /// The scene graph is stepped in frames, so frames that fly by at hundreds per second would make everything that finishes loading
        /// "late" in game time (fades and background dims starting after the video does) and the output would depend on the speed of the GPU.
        /// </summary>
        public volatile bool PaceFrames = true;

        protected override void UpdateFrame()
        {
            if (PaceFrames)
                Thread.Sleep(16);

            if (Pipelined && !waitGate(updateGate))
                return;

            if (debug && Clock.FrameIndex % 120 == 0) Console.Error.WriteLine($"[dbg] update {Clock.FrameIndex} drawSeq {drawSequence}");

            using (Profiler.Measure("update"))
            {
                Clock.Advance();
                sceneClock?.ProcessFrame();
                base.UpdateFrame();
                UpdateFrameCompleted?.Invoke(Clock.FrameIndex);
            }

            if (Pipelined)
                drawGate.Release();
        }

        /// <summary>When set, most draw calls are skipped (frames before the requested start are simulated but not rendered).</summary>
        public volatile bool SkipDraw;

        private bool pacingHandled;


        protected override void DrawFrame()
        {
            if (Pipelined)
            {
                using (Profiler.Measure("draw-idle"))
                {
                    if (!waitGate(drawGate))
                        return;
                }

                // the frame is claimed by the draw thread within microseconds, the update thread may start the next one now.
                updateGate.Release();
            }

            drawSequence++;
            if (debug && drawSequence % 120 == 0) Console.Error.WriteLine($"[dbg] draw {drawSequence} drawn {DrawnFrame}");

            // still draw once in a while so texture uploads etc. keep flowing.
            if (SkipDraw && drawSequence % 20 != 0)
                return;

            if (!pacingHandled && Renderer != null)
            {
                pacingHandled = true;
                if (Environment.GetEnvironmentVariable("OSU_RENDER_KEEP_PACING") != "1")
                    MetalPacing.Disable(Renderer);
            }

            if (WantOffscreen && !MetalPacing.OffscreenActive && Renderer != null && Window != null)
                MetalPacing.InstallOffscreen(Renderer, Window.ClientSize.Width, Window.ClientSize.Height);

            using var _ = Profiler.Measure("draw(total)");
            base.DrawFrame();
        }

        public void SetMinWindowSize(Size size)
        {
            try
            {
                if (Window != null) Window.MinSize = size;
            }
            catch (Exception e)
            {
                Logger.Log($"Could not lower the minimum window size: {e.Message}", LoggingTarget.Runtime, LogLevel.Important);
            }
        }

        protected override void Swap()
        {
            using var _ = Profiler.Measure("swap(total)");
            FrameRendered?.Invoke();
            using (Profiler.Measure("swap(base)"))
            {
                // frames rendered offscreen are never presented (see MetalPacing.InstallOffscreen).
                if (MetalPacing.OffscreenActive)
                    return;

                base.Swap();
            }
        }

        private MethodInfo? screenshotMethod;

        /// <summary>
        /// Reads back the current backbuffer. Must be called on the draw thread (inside <see cref="FrameRendered"/>).
        /// </summary>
        public Image<Rgba32> ReadBackbuffer()
        {
            screenshotMethod ??= typeof(IRenderer).GetMethod("TakeScreenshot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                                 ?? throw new InvalidOperationException("IRenderer.TakeScreenshot not found");

            return (Image<Rgba32>)screenshotMethod.Invoke(Renderer, null)!;
        }

        public IRenderer? CaptureRenderer => Renderer;

        /// <summary>
        /// Asks for all following frames to be rendered offscreen (no drawables, no presenting). Takes effect on the draw thread as soon as the window has its final size;
        /// only possible with the Metal renderer, see <see cref="MetalPacing.InstallOffscreen"/>.
        /// </summary>
        public volatile bool WantOffscreen;

        public Size ClientSizeInPixels => Window?.ClientSize ?? Size.Empty;

        public float WindowScale => Window != null ? getScale() : 1f;

        private float getScale()
        {
            var prop = Window.GetType().GetProperty("Scale", BindingFlags.Instance | BindingFlags.Public);
            return prop?.GetValue(Window) is float f ? f : 1f;
        }

        public void SetWindowedSize(Size size) => Config.SetValue(FrameworkSetting.WindowedSize, size);
    }
}
