using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Threading;
using osu.Framework.Graphics.Rendering;
using Veldrid;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Asynchronous backbuffer readback for the Veldrid renderers (Metal on macOS).
    /// Each frame the swapchain texture is converted on the GPU to NV12 (BT.709, limited range) with two tiny full screen passes
    /// and blitted into one of a few staging textures on the draw thread without waiting. A worker thread waits for the GPU,
    /// copies the planes into pooled buffers and hands them to the <see cref="VideoEncoder"/>.
    /// Compared to the stock <c>TakeScreenshot</c> (allocate a staging texture, poll a fence in 10 ms steps, convert through ImageSharp, RGBA to ffmpeg)
    /// this moves the colour conversion off the CPU, cuts the pipe traffic by 2.7x and removes every per-frame stall.
    /// </summary>
    public sealed class AsyncReadback : IDisposable
    {
        private const int slots = 4;

        private const string msl = @"
#include <metal_stdlib>
using namespace metal;

struct VOut { float4 pos [[position]]; float2 uv; };

vertex VOut vs_main(uint vid [[vertex_id]])
{
    float2 p = float2((vid << 1) & 2, vid & 2);
    VOut o;
    o.pos = float4(p * 2.0 - 1.0, 0.0, 1.0);
    o.uv = float2(p.x, 1.0 - p.y);
    return o;
}

constant float3 kLuma = float3(0.2126, 0.7152, 0.0722);

fragment float4 fs_y(VOut in [[stage_in]], texture2d<float> tex [[texture(0)]], sampler s [[sampler(0)]])
{
    float3 c = tex.sample(s, in.uv).rgb;
    float y = dot(c, kLuma);
    return float4(16.0 / 255.0 + y * (219.0 / 255.0), 0.0, 0.0, 1.0);
}

fragment float4 fs_uv(VOut in [[stage_in]], texture2d<float> tex [[texture(0)]], sampler s [[sampler(0)]])
{
    // the centre of a 2x2 block of source pixels: the linear filter averages exactly those four.
    float3 c = tex.sample(s, in.uv).rgb;
    float y = dot(c, kLuma);
    float cb = 128.0 / 255.0 + (c.b - y) / 1.8556 * (224.0 / 255.0);
    float cr = 128.0 / 255.0 + (c.r - y) / 1.5748 * (224.0 / 255.0);
    return float4(cb, cr, 0.0, 1.0);
}
";

        private readonly GraphicsDevice device;
        private readonly CommandList commands;
        private readonly Texture source;
        private readonly Texture copyOfSource;
        private readonly Texture yTarget, uvTarget;
        private readonly Framebuffer yFramebuffer, uvFramebuffer;
        private readonly Pipeline yPipeline, uvPipeline;
        private readonly ResourceSet resources;
        private readonly Texture[] yStaging = new Texture[slots];
        private readonly Texture[] uvStaging = new Texture[slots];
        private readonly Fence[] fences = new Fence[slots];
        private readonly BlockingCollection<Job> pending = new BlockingCollection<Job>(slots);
        private readonly SemaphoreSlim free = new SemaphoreSlim(slots, slots);
        private readonly Thread worker;
        private readonly VideoEncoder encoder;
        private readonly uint width, height;

        private int nextSlot;
        private volatile Exception? error;

        private readonly record struct Job(int Slot, int Repeat);

        public Exception? Error => error;

        /// <summary>
        /// Returns whether GPU NV12 conversion is possible with this renderer (Metal, even frame size, 8 bit BGRA/RGBA swapchain).
        /// </summary>
        public static bool IsSupported(IRenderer renderer, int width, int height) => probe(renderer, width, height) != null;

        private static GraphicsDevice? probe(IRenderer renderer, int width, int height)
        {
            var prop = renderer.GetType().GetProperty("Device", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            if (prop?.GetValue(renderer) is not GraphicsDevice dev || dev.BackendType != GraphicsBackend.Metal)
                return null;

            var target = dev.SwapchainFramebuffer?.ColorTargets[0].Target;

            if (target == null || target.Width != width || target.Height != height || width % 2 != 0 || height % 2 != 0)
                return null;

            if (target.Format != PixelFormat.B8G8R8A8UNorm && target.Format != PixelFormat.R8G8B8A8UNorm)
                return null;

            return dev;
        }

        public AsyncReadback(IRenderer renderer, VideoEncoder encoder, int width, int height)
        {
            device = probe(renderer, width, height) ?? throw new InvalidOperationException("Asynchronous readback is not supported by this renderer.");
            this.encoder = encoder;
            this.width = (uint)width;
            this.height = (uint)height;

            var factory = device.ResourceFactory;
            source = device.SwapchainFramebuffer.ColorTargets[0].Target;
            commands = factory.CreateCommandList();

            // the swapchain texture can not be sampled: take a GPU side copy of it first.
            copyOfSource = factory.CreateTexture(TextureDescription.Texture2D(this.width, this.height, 1, 1, source.Format, TextureUsage.Sampled));

            yTarget = factory.CreateTexture(TextureDescription.Texture2D(this.width, this.height, 1, 1, PixelFormat.R8UNorm, TextureUsage.RenderTarget));
            uvTarget = factory.CreateTexture(TextureDescription.Texture2D(this.width / 2, this.height / 2, 1, 1, PixelFormat.R8G8UNorm, TextureUsage.RenderTarget));
            yFramebuffer = factory.CreateFramebuffer(new FramebufferDescription(null, yTarget));
            uvFramebuffer = factory.CreateFramebuffer(new FramebufferDescription(null, uvTarget));

            var layout = factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("tex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("samp", ResourceKind.Sampler, ShaderStages.Fragment)));

            resources = factory.CreateResourceSet(new ResourceSetDescription(layout, copyOfSource, device.LinearSampler));

            byte[] code = Encoding.UTF8.GetBytes(msl);
            var vertex = factory.CreateShader(new ShaderDescription(ShaderStages.Vertex, code, "vs_main"));
            var fragmentY = factory.CreateShader(new ShaderDescription(ShaderStages.Fragment, code, "fs_y"));
            var fragmentUv = factory.CreateShader(new ShaderDescription(ShaderStages.Fragment, code, "fs_uv"));

            yPipeline = makePipeline(factory, layout, vertex, fragmentY, yFramebuffer);
            uvPipeline = makePipeline(factory, layout, vertex, fragmentUv, uvFramebuffer);

            for (int i = 0; i < slots; i++)
            {
                yStaging[i] = factory.CreateTexture(TextureDescription.Texture2D(this.width, this.height, 1, 1, PixelFormat.R8UNorm, TextureUsage.Staging));
                uvStaging[i] = factory.CreateTexture(TextureDescription.Texture2D(this.width / 2, this.height / 2, 1, 1, PixelFormat.R8G8UNorm, TextureUsage.Staging));
                fences[i] = factory.CreateFence(false);
            }

            worker = new Thread(workLoop) { IsBackground = true, Name = "frame-readback" };
            worker.Start();
        }

        private static Pipeline makePipeline(ResourceFactory factory, ResourceLayout layout, Shader vertex, Shader fragment, Framebuffer target)
        {
            return factory.CreateGraphicsPipeline(new GraphicsPipelineDescription(
                BlendStateDescription.SINGLE_OVERRIDE_BLEND,
                DepthStencilStateDescription.DISABLED,
                RasterizerStateDescription.CULL_NONE,
                Veldrid.PrimitiveTopology.TriangleList,
                new ShaderSetDescription(Array.Empty<VertexLayoutDescription>(), new[] { vertex, fragment }),
                layout,
                target.OutputDescription));
        }

        /// <summary>
        /// Queue the frame which has just been rendered. Must be called on the draw thread, after the frame's commands have been submitted (i.e. in Swap, before presenting).
        /// Blocks only when all staging textures are still in flight.
        /// </summary>
        public void Request(int repeat)
        {
            if (error != null)
                throw new InvalidOperationException("Frame readback failed: " + error.Message, error);

            using (Profiler.Measure("readback-wait"))
                free.Wait();

            int slot = nextSlot;
            nextSlot = (nextSlot + 1) % slots;

            using (Profiler.Measure("readback-issue"))
            {
                fences[slot].Reset();
                commands.Begin();
                commands.CopyTexture(source, copyOfSource);

                commands.SetFramebuffer(yFramebuffer);
                commands.SetFullViewports();
                commands.SetPipeline(yPipeline);
                commands.SetGraphicsResourceSet(0, resources);
                commands.Draw(3);

                commands.SetFramebuffer(uvFramebuffer);
                commands.SetFullViewports();
                commands.SetPipeline(uvPipeline);
                commands.SetGraphicsResourceSet(0, resources);
                commands.Draw(3);

                commands.CopyTexture(yTarget, yStaging[slot]);
                commands.CopyTexture(uvTarget, uvStaging[slot]);
                commands.End();
                device.SubmitCommands(commands, fences[slot]);
            }

            pending.Add(new Job(slot, repeat));
        }

        private void workLoop()
        {
            try
            {
                foreach (var job in pending.GetConsumingEnumerable())
                {
                    using (Profiler.Measure("worker-gpuwait"))
                        waitFor(fences[job.Slot]);

                    var buf = encoder.Rent();

                    using (Profiler.Measure("worker-copy"))
                    {
                        copyPlane(yStaging[job.Slot], buf, 0, (int)width);
                        copyPlane(uvStaging[job.Slot], buf, (int)(width * height), (int)width);
                    }

                    free.Release();

                    using (Profiler.Measure("worker-submit"))
                        encoder.Submit(buf, job.Repeat);
                }
            }
            catch (Exception e)
            {
                error = e;
                free.Release(slots);
            }
        }

        private unsafe void copyPlane(Texture staging, byte[] dest, int offset, int rowBytes)
        {
            var map = device.Map(staging, MapMode.Read);

            try
            {
                byte* src = (byte*)map.Data;
                int rows = (int)staging.Height;

                fixed (byte* d = &dest[offset])
                {
                    if (map.RowPitch == rowBytes)
                        Buffer.MemoryCopy(src, d, dest.Length - offset, (long)rowBytes * rows);
                    else
                    {
                        for (int y = 0; y < rows; y++)
                            Buffer.MemoryCopy(src + (long)y * map.RowPitch, d + (long)y * rowBytes, rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                device.Unmap(staging);
            }
        }

        private static void waitFor(Fence fence)
        {
            // the Metal backend signals fences from a completion handler; the stock code polls every 10 ms which costs more than the frame itself.
            int spins = 0;
            long start = Environment.TickCount64;

            while (!fence.Signaled)
            {
                if (++spins < 200)
                    Thread.Yield();
                else
                    Thread.Sleep(0);

                if (Environment.TickCount64 - start > 10000)
                    throw new TimeoutException("The GPU did not finish a frame within 10 seconds.");
            }
        }

        /// <summary>Waits until every requested frame has been handed to the encoder.</summary>
        public void Drain()
        {
            pending.CompleteAdding();
            worker.Join();

            if (error != null)
                throw new InvalidOperationException("Frame readback failed: " + error.Message, error);
        }

        public void Dispose()
        {
            if (!pending.IsAddingCompleted) pending.CompleteAdding();
            worker.Join(2000);
        }
    }
}
