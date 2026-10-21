using System;
using System.Collections.Generic;
using System.Reflection;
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
            defaultOverrides[FrameworkSetting.ExecutionMode] = ExecutionMode.SingleThread;
            defaultOverrides[FrameworkSetting.WindowMode] = WindowMode.Windowed;
            defaultOverrides[FrameworkSetting.FrameSync] = FrameSync.Unlimited;

            base.SetupConfig(defaultOverrides);

            // this storage is exclusively ours, so we can force values.
            Config.SetValue(FrameworkSetting.AudioDevice, "No sound");
            Config.SetValue(FrameworkSetting.VolumeUniversal, 0.0);
            Config.SetValue(FrameworkSetting.ExecutionMode, ExecutionMode.SingleThread);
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

        protected override void UpdateFrame()
        {
            Clock.Advance();
            sceneClock?.ProcessFrame();
            base.UpdateFrame();
        }

        /// <summary>When set, most draw calls are skipped (frames before the requested start are simulated but not rendered).</summary>
        public bool SkipDraw;

        protected override void DrawFrame()
        {
            // still draw once in a while so texture uploads etc. keep flowing.
            if (SkipDraw && Clock.FrameIndex % 20 != 0)
                return;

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
            FrameRendered?.Invoke();
            base.Swap();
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
