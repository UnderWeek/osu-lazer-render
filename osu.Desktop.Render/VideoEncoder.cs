using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Streams raw RGBA frames into an ffmpeg process which encodes H.264 / HEVC (see <see cref="VideoProfile"/>; in vertical mode the Shorts filter graph runs inside the same process).
    /// Frames are written on a background thread so that capturing the next frame overlaps with encoding.
    /// </summary>
    public class VideoEncoder : IDisposable
    {
        private readonly Process ffmpeg;
        private readonly Thread writer;
        private readonly BlockingCollection<byte[]> queue = new BlockingCollection<byte[]>(6);
        private readonly ConcurrentBag<byte[]> pool = new ConcurrentBag<byte[]>();
        private readonly StringBuilder stderr = new StringBuilder();
        private readonly int frameBytes;
        private Exception? writeError;

        public long FramesWritten { get; private set; }

        public VideoEncoder(RenderOptions o, string outputPath)
        {
            frameBytes = o.RenderWidth * o.RenderHeight * 4;

            var psi = new ProcessStartInfo(o.FfmpegPath)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };

            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
            args.AddRange(inputArgs(o));
            args.AddRange(outputArgs(o, outputPath));

            foreach (string a in args)
                psi.ArgumentList.Add(a);

            ffmpeg = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg");
            ffmpeg.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data);
            };
            ffmpeg.BeginErrorReadLine();
            ffmpeg.OutputDataReceived += (_, _) => { };
            ffmpeg.BeginOutputReadLine();

            writer = new Thread(writeLoop) { IsBackground = true, Name = "ffmpeg-writer" };
            writer.Start();
        }

        /// <summary>
        /// INPUT side: how the captured frames arrive on stdin. Keep everything about the pixel format / frame size here
        /// (the frame-capture code owns this part).
        /// </summary>
        private static IEnumerable<string> inputArgs(RenderOptions o) => new[]
        {
            "-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{o.RenderWidth}x{o.RenderHeight}", "-framerate", o.Fps.ToString(),
            "-i", "-",
        };

        /// <summary>
        /// OUTPUT side: extra inputs, filter graph, encoder (see <see cref="VideoProfile"/>) and container flags.
        /// In vertical mode the whole Shorts graph runs here, so the final video is encoded exactly once.
        /// </summary>
        private static IEnumerable<string> outputArgs(RenderOptions o, string outputPath)
        {
            var a = new List<string>();

            if (VerticalProcessor.IsEnabled(o))
            {
                string? image = VerticalProcessor.ResolveImage(o);
                if (image != null) a.AddRange(new[] { "-i", image });
                a.AddRange(new[] { "-filter_complex", VerticalProcessor.BuildVideoGraph(o, image), "-map", "[v]" });
            }
            else
                a.AddRange(new[] { "-vf", $"scale={o.Width}:{o.Height}:flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p" });

            a.AddRange(VideoProfile.Args(o));
            a.AddRange(new[] { "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv", "-movflags", "+faststart", outputPath });
            return a;
        }

        private void writeLoop()
        {
            var stream = ffmpeg.StandardInput.BaseStream;

            try
            {
                foreach (var buf in queue.GetConsumingEnumerable())
                {
                    if (writeError == null)
                    {
                        try
                        {
                            stream.Write(buf, 0, frameBytes);
                        }
                        catch (Exception e)
                        {
                            writeError = e;
                        }
                    }

                    pool.Add(buf);
                }
            }
            finally
            {
                try
                {
                    stream.Close();
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Rent a buffer for one frame.
        /// </summary>
        public byte[] Rent() => pool.TryTake(out var b) ? b : new byte[frameBytes];

        /// <summary>
        /// Queue a frame for encoding (blocks when the encoder is behind).
        /// </summary>
        public void Submit(byte[] frame, int repeat = 1)
        {
            if (writeError != null)
                throw new IOException($"ffmpeg stopped accepting frames: {writeError.Message}\n{stderrText}", writeError);

            // the same buffer may be queued multiple times (duplicated frames); copy for all but the last submission.
            for (int i = 0; i < repeat; i++)
            {
                byte[] b;

                if (i == repeat - 1)
                    b = frame;
                else
                {
                    b = Rent();
                    Buffer.BlockCopy(frame, 0, b, 0, frameBytes);
                }

                queue.Add(b);
                FramesWritten++;
            }
        }

        private string stderrText
        {
            get
            {
                lock (stderr) return stderr.ToString();
            }
        }

        /// <summary>
        /// Finish the video file. Throws when ffmpeg failed.
        /// </summary>
        public void Complete()
        {
            queue.CompleteAdding();
            writer.Join();
            ffmpeg.WaitForExit();

            if (ffmpeg.ExitCode != 0)
                throw new InvalidOperationException($"ffmpeg video encoding failed (exit {ffmpeg.ExitCode}):\n{stderrText}");
        }

        public void Dispose()
        {
            try
            {
                if (!queue.IsAddingCompleted) queue.CompleteAdding();
                if (!ffmpeg.HasExited) ffmpeg.Kill();
            }
            catch
            {
            }
        }
    }
}
