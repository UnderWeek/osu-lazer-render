using osu.Framework.Timing;

namespace osu.Desktop.Render
{
    /// <summary>
    /// A clock which only advances when explicitly told to. One step is made per rendered frame
    /// which makes everything that is driven by it (scene graph, gameplay clock, transforms) fully deterministic.
    /// </summary>
    public class FrameClock : IClock
    {
        private double time;

        public double FrameDuration { get; }

        public long FrameIndex { get; private set; }

        public FrameClock(double fps)
        {
            FrameDuration = 1000.0 / fps;
        }

        public double CurrentTime => time;

        public double Rate => 1;

        public bool IsRunning => true;

        public void Advance()
        {
            FrameIndex++;
            time = FrameIndex * FrameDuration;
        }
    }
}
