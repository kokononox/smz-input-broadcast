using System.Drawing;
using System.Windows.Forms;

namespace Smz.MirrorMaster;

internal sealed class ScreenRegionSelector : Form
{
    private Point _start;
    private Rectangle _selection;
    private bool _dragging;

    internal Rectangle? SelectedRegion { get; private set; }

    internal ScreenRegionSelector()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        BackColor = Color.Black;
        Opacity = 0.38;
        DoubleBuffered = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        const string instruction = "Drag a tight box around the SMZDATA row — Esc cancels";
        using var font = new Font("Segoe UI", 15, FontStyle.Bold);
        SizeF measured = e.Graphics.MeasureString(instruction, font);
        var banner = new RectangleF(20, 20, measured.Width + 28, measured.Height + 16);
        using var background = new SolidBrush(Color.FromArgb(235, 20, 20, 24));
        using var text = new SolidBrush(Color.White);
        e.Graphics.FillRectangle(background, banner);
        e.Graphics.DrawString(instruction, font, text, banner.X + 14, banner.Y + 8);

        if (_dragging || _selection.Width > 0)
        {
            using var pen = new Pen(Color.Lime, 2);
            e.Graphics.DrawRectangle(pen, _selection);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _start = e.Location;
        _selection = new Rectangle(_start, System.Drawing.Size.Empty);
        _dragging = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _selection = MakeRectangle(_start, e.Location);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging || e.Button != MouseButtons.Left) return;
        _dragging = false;
        _selection = MakeRectangle(_start, e.Location);
        if (_selection.Width is < 120 or > 2400 || _selection.Height is < 10 or > 120)
        {
            _selection = Rectangle.Empty;
            Invalidate();
            return;
        }

        SelectedRegion = new Rectangle(
            Bounds.Left + _selection.Left,
            Bounds.Top + _selection.Top,
            _selection.Width,
            _selection.Height);
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static Rectangle MakeRectangle(Point first, Point second)
        => new(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
            Math.Abs(first.X - second.X), Math.Abs(first.Y - second.Y));
}
