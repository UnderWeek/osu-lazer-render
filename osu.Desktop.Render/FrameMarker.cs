using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Primitives;
using osuTK;

namespace osu.Desktop.Render
{
    /// <summary>
    /// An invisible drawable which carries the index of the update frame it was built in to the draw thread:
    /// when its draw node is drawn, <see cref="RenderGameHost.DrawnFrame"/> is set. This tells the (pipelined) draw thread exactly which update frame
    /// it is rendering, independent of how far the update thread has run ahead.
    /// </summary>
    public partial class FrameMarker : Drawable
    {
        private readonly RenderGameHost host;

        internal long Frame;

        public FrameMarker(RenderGameHost host)
        {
            this.host = host;
            Size = new Vector2(1);
        }

        // always present even though nothing is ever drawn by it.
        public override bool IsPresent => true;

        protected override void Update()
        {
            base.Update();
            Frame = host.Clock.FrameIndex;
            Invalidate(Invalidation.DrawNode); // draw nodes only re-apply their state when the drawable was invalidated
        }

        protected override DrawNode CreateDrawNode() => new MarkerDrawNode(this, host);

        private class MarkerDrawNode : DrawNode
        {
            private readonly FrameMarker source;
            private readonly RenderGameHost host;
            private long frame;

            public MarkerDrawNode(FrameMarker source, RenderGameHost host)
                : base(source)
            {
                this.source = source;
                this.host = host;
            }

            public override void ApplyState()
            {
                base.ApplyState();
                frame = source.Frame;
            }

            protected override void Draw(IRenderer renderer)
            {
                base.Draw(renderer);
                host.DrawnFrame = frame;
            }
        }
    }
}
