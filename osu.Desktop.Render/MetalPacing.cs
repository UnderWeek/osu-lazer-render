using System;
using System.Reflection;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Logging;
using Veldrid;

namespace osu.Desktop.Render
{
    /// <summary>
    /// The Veldrid Metal backend makes <c>Renderer.WaitUntilNextFrameReady()</c> block until the next CVDisplayLink tick (the display refresh),
    /// which caps every frame at the refresh interval no matter how fast the GPU is. An offline renderer has no use for that:
    /// detach the display link callback so the wait returns immediately.
    /// </summary>
    public static class MetalPacing
    {
        private static Texture? offscreen;

        /// <summary>True once frames are rendered into an offscreen texture instead of the window's drawables.</summary>
        public static bool OffscreenActive => offscreen != null;

        /// <summary>The BGRA8 texture which frames are rendered into once <see cref="OffscreenActive"/>.</summary>
        public static Texture? OffscreenTexture => offscreen;

        /// <summary>
        /// Redirects all rendering of the main framebuffer into an offscreen texture. CAMetalLayer hands out only three drawables and only recycles them
        /// on the compositor's schedule (the display refresh, even for a hidden window and even when they are never presented): <c>nextDrawable</c> then
        /// blocks the render thread and caps the frame rate at 120 fps. The video frames are read back from the framebuffer texture anyway, nothing needs
        /// to be shown on screen. Everything is done by swapping the texture the swapchain framebuffer renders to; when anything goes wrong rendering
        /// simply stays on the regular path.
        /// </summary>
        public static bool InstallOffscreen(IRenderer renderer, int width, int height)
        {
            try
            {
                const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                var prop = renderer.GetType().GetProperty("Device", all);

                if (prop?.GetValue(renderer) is not GraphicsDevice { BackendType: GraphicsBackend.Metal } device)
                    return false;

                // make sure the swapchain holds a drawable: it then never asks for another one (which would also reset the texture swapped in below).
                var swapchain = device.MainSwapchain;
                swapchain.GetType().GetMethod("EnsureDrawableAvailable", all)?.Invoke(swapchain, null);

                var target = device.SwapchainFramebuffer.ColorTargets[0].Target;

                // the swapchain must already have the final size: a later resize would bring a real drawable back.
                if (target.Width != width || target.Height != height)
                    return false;

                var texture = device.ResourceFactory.CreateTexture(TextureDescription.Texture2D(target.Width, target.Height, 1, 1, PixelFormat.B8G8R8A8UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));

                object native = texture.GetType().GetProperty("DeviceTexture", all)?.GetValue(texture) ?? throw new InvalidOperationException("DeviceTexture not found");
                var field = target.GetType().GetField("deviceTexture", all) ?? throw new InvalidOperationException("deviceTexture not found");

                // the swapchain keeps holding its current drawable (so it never asks for a new one) and never presents it.
                field.SetValue(target, native);
                offscreen = texture;

                if (Environment.GetEnvironmentVariable("OSU_RENDER_DEBUG") == "1")
                    Console.Error.WriteLine($"[dbg] offscreen installed {width}x{height}, swapchain texture format {target.Format}, {target.GetType().Name}");
                return true;
            }
            catch (Exception e)
            {
                Logger.Log($"Could not render offscreen: {e.Message}", LoggingTarget.Runtime, LogLevel.Important);
                return false;
            }
        }

        public static bool Disable(IRenderer renderer)
        {
            try
            {
                var prop = renderer.GetType().GetProperty("Device", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (prop?.GetValue(renderer) is not GraphicsDevice { BackendType: GraphicsBackend.Metal } device)
                    return false;

                // CAMetalLayer.displaySyncEnabled: presented drawables are only recycled on a display refresh, which caps the frame rate at the refresh rate (120 Hz on ProMotion).
                if (Environment.GetEnvironmentVariable("OSU_RENDER_DEBUG") == "1")
                    Console.Error.WriteLine($"[dbg] SyncToVerticalBlank was {device.SyncToVerticalBlank}");

                device.SyncToVerticalBlank = false;

                const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                var type = device.GetType();

                var link = type.GetField("displayLink", all)?.GetValue(device);
                var evt = type.GetField("nextFrameReadyEvent", all);

                if (link == null || evt == null)
                    return false;

                // drop the subscribers of the display link first, then the wait handle (WaitForNextFrameReady null-checks it).
                link.GetType().GetField("Callback", all)?.SetValue(link, null);
                evt.SetValue(device, null);
                return true;
            }
            catch (Exception e)
            {
                Logger.Log($"Could not disable Metal display link pacing: {e.Message}", LoggingTarget.Runtime, LogLevel.Important);
                return false;
            }
        }
    }
}
