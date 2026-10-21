using System;
using System.Threading.Tasks;
using osu.Framework.Audio.Track;
using osu.Framework.Timing;

namespace osu.Desktop.Render
{
    /// <summary>
    /// A silent track whose time is driven by an explicit frame-stepped clock instead of the system clock or an audio device.
    /// This makes the gameplay clock (which follows the beatmap track) perfectly deterministic.
    /// Playback rate (mods like DT / HT / NC) is taken from the usual track adjustments.
    /// </summary>
    public class DeterministicTrack : Track
    {
        private readonly IClock clock;
        private readonly object sync = new object();

        private bool running;
        private double anchorTime;
        private double anchorClock;
        private double anchorRate = 1;

        public DeterministicTrack(IClock clock, double length, string name = "deterministic")
            : base(name)
        {
            this.clock = clock;
            Length = length;
        }

        public override bool IsRunning
        {
            get
            {
                lock (sync)
                {
                    update();
                    return running;
                }
            }
        }

        public override double CurrentTime
        {
            get
            {
                lock (sync)
                {
                    update();
                    return anchorTime;
                }
            }
        }

        /// <summary>Roll the anchor forward to the current clock time.</summary>
        private void update()
        {
            double now = clock.CurrentTime;

            if (running)
            {
                anchorTime += (now - anchorClock) * anchorRate;

                if (anchorTime >= Length)
                {
                    anchorTime = Length;
                    running = false;
                }
            }

            anchorClock = now;
            anchorRate = Rate;
        }

        public override bool Seek(double seek)
        {
            lock (sync)
            {
                update();
                double clamped = Math.Clamp(seek, 0, Length);
                anchorTime = clamped;
                return clamped == seek;
            }
        }

        public override Task<bool> SeekAsync(double seek) => Task.FromResult(Seek(seek));

        public override void Start()
        {
            lock (sync)
            {
                update();

                if (Length == 0 || anchorTime >= Length)
                    return;

                running = true;
            }
        }

        public override Task StartAsync()
        {
            Start();
            return Task.CompletedTask;
        }

        public override void Stop()
        {
            lock (sync)
            {
                update();
                running = false;
            }
        }

        public override Task StopAsync()
        {
            Stop();
            return Task.CompletedTask;
        }

        public override void Reset()
        {
            lock (sync)
            {
                running = false;
                anchorTime = 0;
            }

            base.Reset();
        }
    }
}
