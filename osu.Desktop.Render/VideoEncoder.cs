using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Streams raw RGBA frames into an ffmpeg process which encodes H.264.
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

        public VideoEncoder(RenderOptions o, string outputPath, string inputPixelFormat = "rgba")
        {
            bool nv12 = inputPixelFormat == "nv12";
            frameBytes = nv12 ? o.RenderWidth * o.RenderHeight * 3 / 2 : o.RenderWidth * o.RenderHeight * 4;

            var psi = new ProcessStartInfo(o.FfmpegPath)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };

            foreach (string a in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-y",
                         "-f", "rawvideo", "-pix_fmt", inputPixelFormat, "-s", $"{o.RenderWidth}x{o.RenderHeight}", "-framerate", o.Fps.ToString(),
                         "-i", "-",
                         "-vf", nv12 ? "setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709" : $"scale={o.Width}:{o.Height}:flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p",
                     })
                psi.ArgumentList.Add(a);

            // in vertical mode this is only an intermediate file which is re-encoded afterwards: keep it near-lossless.
            bool vertical = o.Effective.TryGetValue("Vertical", out string? v) && v == "true";

            if (vertical)
            {
                foreach (string a in new[] { "-c:v", "libx264", "-preset", o.Preset ?? "veryfast", "-crf", o.Preset != null ? o.Crf.ToString() : "12", "-g", (o.Fps * 4).ToString() })
                    psi.ArgumentList.Add(a);
            }
            else if (o.Encoder == "h264_videotoolbox")
            {
                foreach (string a in new[] { "-c:v", "h264_videotoolbox", "-b:v", $"{Math.Max(16, 16 * o.Fps / 60)}M", "-g", (o.Fps * 4).ToString(), "-allow_sw", "1" })
                    psi.ArgumentList.Add(a);
            }
            else
            {
                foreach (string a in new[] { "-c:v", o.Encoder, "-preset", o.Preset ?? "fast", "-crf", o.Crf.ToString(), "-g", (o.Fps * 4).ToString() })
                    psi.ArgumentList.Add(a);
            }

            foreach (string a in new[] { "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv", "-movflags", "+faststart", outputPath })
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
