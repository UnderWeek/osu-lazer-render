using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace osu.Desktop.Render
{
    /// <summary>
    /// Renders the audio track offline (beatmap music placed according to the recorded track positions of every video frame,
    /// plus all hit sounds placed on the frame they were triggered on) and muxes it with the silent video.
    /// </summary>
    public class AudioMuxer
    {
        private const int sample_rate = 44100;

        // OsuGameBase drops the track volume by this amount to leave headroom for sound effects.
        private const double global_track_volume = 0.8;

        private readonly RenderOptions o;
        private readonly RenderSession s;

        public AudioMuxer(RenderOptions o, RenderSession s)
        {
            this.o = o;
            this.s = s;
        }

        public void Run()
        {
            int frames = s.FrameTrackTimes.Count;
            double frameMs = 1000.0 / o.Fps;
            long totalSamples = (long)Math.Ceiling(frames / (double)o.Fps * sample_rate) + sample_rate / 10;
            float[] mix = new float[totalSamples * 2];

            Console.WriteLine("Rendering audio...");
            int musicSegments = mixMusic(mix, frames, frameMs);
            int placed = mixHitsounds(mix);
            Console.WriteLine($"  music segments: {musicSegments}, hit sounds placed: {placed}");

            muxWithAudio(mix, frames);
        }

        #region music

        private int mixMusic(float[] mix, int frames, double frameMs)
        {
            if (s.AudioFilePath == null || !File.Exists(s.AudioFilePath))
            {
                Console.WriteLine("  (beatmap audio file not found, the video will have no music)");
                return 0;
            }

            // measured playback rate of the track (mods like DT / HT / NC) from how far it advanced while running.
            var advances = new List<double>();
            for (int k = 0; k + 1 < frames; k++)
            {
                if (s.FrameTrackRunning[k] && s.FrameTrackRunning[k + 1])
                {
                    double d = (s.FrameTrackTimes[k + 1] - s.FrameTrackTimes[k]) / frameMs;
                    if (d > 0.2 && d < 4) advances.Add(d);
                }
            }

            double rate = 1;
            if (advances.Count > 0)
            {
                advances.Sort();
                rate = Math.Round(advances[advances.Count / 2], 3);
            }

            string? filter = null;
            if (Math.Abs(rate - 1) > 0.001)
            {
                filter = s.PitchAdjusted
                    ? $"asetrate={(sample_rate * rate).ToString("F1", CultureInfo.InvariantCulture)},aresample={sample_rate}"
                    : atempoChain(rate);
            }

            Console.WriteLine($"  music: rate {rate:F3}{(s.PitchAdjusted ? " (pitch adjusted)" : string.Empty)}");

            float[] music = decode(s.AudioFilePath, null, filter);

            double gain = global_track_volume * s.MusicVolume;
            int count = 0;
            int a = -1;

            for (int k = 0; k <= frames; k++)
            {
                bool ok = false;

                if (k + 1 < frames && s.FrameTrackRunning[k] && s.FrameTrackRunning[k + 1])
                {
                    double d = s.FrameTrackTimes[k + 1] - s.FrameTrackTimes[k];
                    double expected = rate * frameMs;
                    ok = Math.Abs(d - expected) <= Math.Max(2.0, expected * 0.2);
                }

                if (ok)
                {
                    if (a < 0) a = k;
                    continue;
                }

                if (a >= 0)
                {
                    copySegment(mix, music, gain, a, k, rate);
                    count++;
                    a = -1;
                }
            }

            return count;
        }

        private void copySegment(float[] mix, float[] music, double gain, int startFrame, int endFrame, double rate)
        {
            long dst = (long)Math.Round(startFrame * (double)sample_rate / o.Fps);
            long dstEnd = (long)Math.Round(endFrame * (double)sample_rate / o.Fps);
            // position in the (already rate adjusted) music buffer.
            long src = (long)Math.Round(s.FrameTrackTimes[startFrame] / rate / 1000.0 * sample_rate);

            for (long i = 0; i < dstEnd - dst; i++)
            {
                long si = src + i;
                long di = dst + i;
                if (si < 0 || si * 2 + 1 >= music.Length || di * 2 + 1 >= mix.Length) continue;

                mix[di * 2] += (float)(music[si * 2] * gain);
                mix[di * 2 + 1] += (float)(music[si * 2 + 1] * gain);
            }
        }

        private static string atempoChain(double rate)
        {
            var parts = new List<string>();
            double r = rate;

            while (r > 2.0)
            {
                parts.Add("atempo=2.0");
                r /= 2.0;
            }

            while (r < 0.5)
            {
                parts.Add("atempo=0.5");
                r /= 0.5;
            }

            parts.Add($"atempo={r.ToString("F5", CultureInfo.InvariantCulture)}");
            return string.Join(",", parts);
        }

        #endregion

        #region hit sounds

        private int mixHitsounds(float[] mix)
        {
            var decoded = new Dictionary<string, float[]?>();
            int placed = 0;

            List<HitsoundEvent> events;
            lock (s.Hitsounds)
                events = s.Hitsounds.ToList();

            foreach (var ev in events)
            {
                long at = (long)Math.Round(ev.VideoFrame * (double)sample_rate / o.Fps);
                if (ev.VideoFrame < 0) continue;

                float left = 1, right = 1;
                if (ev.Balance is double bal)
                {
                    // positional hit sounds: balance in [-1, 1] scaled by the user's positional level (and osu!'s SFX_STEREO_STRENGTH).
                    double pan = bal * s.PositionalLevel;
                    left = (float)(1 - Math.Max(0, pan));
                    right = (float)(1 + Math.Min(0, pan));
                }

                foreach (var (key, volume) in ev.Samples)
                {
                    if (!decoded.TryGetValue(key, out float[]? pcm))
                    {
                        var src = s.Samples[key]!;
                        pcm = decodeSample(src);
                        decoded[key] = pcm;
                    }

                    if (pcm == null) continue;

                    double gain = s.EffectVolume * s.HitsoundVolume * (volume / 100.0);

                    for (long i = 0; i < pcm.Length / 2; i++)
                    {
                        long di = at + i;
                        if (di * 2 + 1 >= mix.Length) break;

                        mix[di * 2] += (float)(pcm[i * 2] * gain * left);
                        mix[di * 2 + 1] += (float)(pcm[i * 2 + 1] * gain * right);
                    }

                    placed++;
                }
            }

            return placed;
        }

        private float[]? decodeSample(SampleSource src)
        {
            try
            {
                if (src.Path != null)
                    return decode(src.Path, null, null);

                string tmp = Path.Combine(o.TempDirectory, $"sample-{Guid.NewGuid():N}{src.Extension}");
                File.WriteAllBytes(tmp, src.Data!);
                return decode(tmp, null, null);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"  warning: failed to decode a hit sample: {e.Message}");
                return null;
            }
        }

        #endregion

        /// <summary>Decode any audio file to interleaved stereo float samples at 44.1kHz using ffmpeg.</summary>
        private float[] decode(string path, string? seekArgs, string? audioFilter)
        {
            var psi = new ProcessStartInfo(o.FfmpegPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            foreach (string a in new[] { "-hide_banner", "-loglevel", "error", "-i", path, "-vn", "-ac", "2", "-ar", sample_rate.ToString() })
                psi.ArgumentList.Add(a);

            if (audioFilter != null)
            {
                psi.ArgumentList.Add("-af");
                psi.ArgumentList.Add(audioFilter);
            }

            foreach (string a in new[] { "-f", "f32le", "pipe:1" })
                psi.ArgumentList.Add(a);

            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            using var ms = new MemoryStream();
            p.StandardOutput.BaseStream.CopyTo(ms);
            p.WaitForExit();

            if (p.ExitCode != 0)
                throw new InvalidOperationException($"ffmpeg failed to decode {path}: {err.GetAwaiter().GetResult()}");

            byte[] bytes = ms.GetBuffer();
            int n = (int)ms.Length / 4;
            n &= ~1;
            float[] result = new float[n];
            Buffer.BlockCopy(bytes, 0, result, 0, n * 4);
            return result;
        }

        /// <summary>Shorts mode fades the audio in and out together with the video.</summary>
        private string verticalFades(int frames)
        {
            if (!VerticalProcessor.IsEnabled(o)) return string.Empty;

            string fades = VerticalProcessor.AudioFades(o, frames / (double)o.Fps);
            return fades.Length > 0 ? "," + fades : string.Empty;
        }

        private void muxWithAudio(float[] mix, int frames)
        {
            var psi = new ProcessStartInfo(o.FfmpegPath)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            // The mix may exceed full scale where music and many hit sounds overlap; a limiter keeps it from clipping.
            foreach (string a in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-y",
                         "-i", s.VideoOnlyPath!,
                         "-f", "f32le", "-ar", sample_rate.ToString(), "-ac", "2", "-i", "-",
                         "-map", "0:v:0", "-map", "1:a:0",
                         "-c:v", "copy",
                         "-af", $"volume={s.MasterVolume.ToString("F3", CultureInfo.InvariantCulture)},alimiter=limit=0.95:level=disabled{verticalFades(frames)}",
                         "-c:a", "aac", "-b:a", "192k", "-ar", sample_rate.ToString(),
                         "-t", (frames / (double)o.Fps).ToString("F4", CultureInfo.InvariantCulture),
                         "-movflags", "+faststart",
                         o.OutputPath,
                     })
                psi.ArgumentList.Add(a);

            Directory.CreateDirectory(Path.GetDirectoryName(o.OutputPath)!);

            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();

            byte[] bytes = new byte[mix.Length * 4];
            Buffer.BlockCopy(mix, 0, bytes, 0, bytes.Length);

            try
            {
                p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                p.StandardInput.Close();
            }
            catch (IOException)
            {
            }

            p.WaitForExit();

            if (p.ExitCode != 0)
                throw new InvalidOperationException($"ffmpeg mux failed: {err.GetAwaiter().GetResult()}");
        }
    }
}
