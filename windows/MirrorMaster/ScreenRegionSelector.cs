using System.Drawing;
using System.Windows.Forms;

namespace Smz.MirrorMaster;

internal sealed class ScreenRegionSelector : Form
{
    private Point _start;
    private Rectangle _selection;
    private bool _dragging;
    private string _hint = "Drag around the FULL SMZDATA row (label through checksum); hold left button. Esc cancels.";
    private bool _invalidSelection;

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
        string instruction = _hint;
        using var font = new Font("Segoe UI", 15, FontStyle.Bold);
        SizeF measured = e.Graphics.MeasureString(instruction, font);
        var banner = new RectangleF(20, 20, measured.Width + 28, measured.Height + 16);
        using var background = new SolidBrush(Color.FromArgb(235, 20, 20, 24));
        using var text = new SolidBrush(Color.White);
        e.Graphics.FillRectangle(background, banner);
        e.Graphics.DrawString(instruction, font, text, banner.X + 14, banner.Y + 8);

        if (_dragging || _selection.Width > 0)
        {
            using var pen = new Pen(_invalidSelection ? Color.OrangeRed : Color.Lime, 2);
            e.Graphics.DrawRectangle(pen, _selection);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _start = e.Location;
        _selection = new Rectangle(_start, System.Drawing.Size.Empty);
        _invalidSelection = false;
        _hint = "Drag a tight box around the SMZDATA row. Esc cancels.";
        _dragging = true;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _selection = MakeRectangle(_start, e.Location);
        _hint = $"Full SMZDATA line — release to capture ({_selection.Width}×{_selection.Height}px); Esc cancels.";
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging || e.Button != MouseButtons.Left) return;
        _dragging = false;
        Capture = false;
        _selection = MakeRectangle(_start, e.Location);
        if (_selection.Width is < 80 or > 2000 || _selection.Height is < 4 or > 100)
        {
            _invalidSelection = true;
            _hint = $"Box rejected ({_selection.Width}×{_selection.Height}px). Need 80–2000 px wide and 4–100 px high; drag the full row.";
            Invalidate();
            return;
        }

        Point screenTopLeft = PointToScreen(_selection.Location);
        Point screenBottomRight = PointToScreen(new Point(_selection.Right, _selection.Bottom));
        Rectangle virtualScreen = SystemInformation.VirtualScreen;
        int left = Math.Max(virtualScreen.Left, screenTopLeft.X - 2);
        int top = Math.Max(virtualScreen.Top, screenTopLeft.Y - 2);
        int right = Math.Min(virtualScreen.Right, screenBottomRight.X + 2);
        int bottom = Math.Min(virtualScreen.Bottom, screenBottomRight.Y + 2);
        SelectedRegion = Rectangle.FromLTRB(left, top, right, bottom);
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
