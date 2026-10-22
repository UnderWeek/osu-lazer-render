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
        public static bool Disable(IRenderer renderer)
        {
            try
            {
                var prop = renderer.GetType().GetProperty("Device", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                if (prop?.GetValue(renderer) is not GraphicsDevice { BackendType: GraphicsBackend.Metal } device)
                    return false;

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
