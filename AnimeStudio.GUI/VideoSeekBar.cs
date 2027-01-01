using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    // Absolute click/drag seeking. A native TrackBar pages towards the cursor,
    // which makes it unsuitable for a video timeline without special handling.
    internal sealed class VideoSeekBar : Control
    {
        public int Maximum => 10000;
        [DefaultValue(100)]
        public int SmallChange { get; set; } = 100;
        private int value;
        private bool dragging;
        [DefaultValue(0)]
        public int Value { get => value; set { int next = Math.Clamp(value, 0, Maximum); if (this.value != next) { this.value = next; Invalidate(); } } }
        public event Action SeekStarted;
        public event Action PositionChanging;
        public event Action SeekRequested;
        public VideoSeekBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            Height = 30; TabStop = true; Cursor = Cursors.Hand; AccessibleName = "Video seek";
            AccessibleRole = AccessibleRole.Slider;
        }
        private int TrackLeft => Math.Max(8, DeviceDpi / 12);
        private int TrackWidth => Math.Max(1, Width - TrackLeft * 2);
        private void SetFromMouse(int x)
        { Value = (int)Math.Round(Math.Clamp((double)(x - TrackLeft) / TrackWidth, 0, 1) * Maximum); PositionChanging?.Invoke(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int y = Height / 2, x = TrackLeft + (int)((long)TrackWidth * Value / Maximum);
            using var track = new SolidBrush(StudioUi.Border);
            using var active = new SolidBrush(Enabled ? StudioUi.Primary : StudioUi.Muted);
            using var thumb = new SolidBrush(Enabled ? StudioUi.Text : StudioUi.Muted);
            e.Graphics.FillRectangle(track, TrackLeft, y - 2, TrackWidth, 4);
            e.Graphics.FillRectangle(active, TrackLeft, y - 2, x - TrackLeft, 4);
            e.Graphics.FillEllipse(thumb, x - 5, y - 5, 10, 10);
            if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            Focus(); dragging = true; Capture = true; SeekStarted?.Invoke(); SetFromMouse(e.X);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        { base.OnMouseMove(e); if (dragging) SetFromMouse(e.X); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging || e.Button != MouseButtons.Left) return;
            SetFromMouse(e.X); dragging = false; Capture = false; SeekRequested?.Invoke();
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (dragging && !Capture) { dragging = false; SeekRequested?.Invoke(); }
        }
        protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int next = e.KeyCode switch { Keys.Left => Value - SmallChange, Keys.Right => Value + SmallChange, Keys.Home => 0, Keys.End => Maximum, _ => -1 };
            if (next < 0 && e.KeyCode != Keys.Left) return;
            Value = next; PositionChanging?.Invoke(); SeekRequested?.Invoke(); e.Handled = e.SuppressKeyPress = true;
        }
    }
}
