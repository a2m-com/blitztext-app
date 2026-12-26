using System.Drawing.Drawing2D;
using Blitztext.Core;

namespace Blitztext.Windows;

/// <summary>Kleine Anzeige unten in der Mitte. Nimmt nie den Fokus, damit der Text im richtigen Feld landet.</summary>
internal sealed class PillForm : Form
{
    private readonly System.Windows.Forms.Timer _frame = new() { Interval = 50 };
    private readonly System.Windows.Forms.Timer _hide = new();
    private readonly Func<float> _level;
    private readonly Func<bool> _listening;
    private bool _ready;
    private readonly float[] _bars = new float[14];
    private PillState _state = PillState.Hidden;
    private string _text = "";

    public PillForm(Func<float> level, Func<bool> listening)
    {
        (_level, _listening) = (level, listening);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 27, 38);
        Font = new Font("Segoe UI", 10f);
        DoubleBuffered = true;
        AccessibleName = "Blitztext-Status";
        _frame.Tick += (_, _) =>
        {
            Array.Copy(_bars, 1, _bars, 0, _bars.Length - 1);
            _bars[^1] = _level();
            if (_state == PillState.Recording && !_ready && _listening())
            {
                _ready = true;
                Place();
            }
            Invalidate();
        };
        _hide.Tick += (_, _) => SetState(PillState.Hidden, "");
    }

    /// <summary>Rot heißt: jetzt sprechen. Vorher ginge der Anfang verloren.</summary>
    private bool Waiting => _state == PillState.Recording && !_ready;

    public string StatusText => _state == PillState.Hidden ? "" : Waiting ? "Moment …" : _text;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            // Nicht aktivierbar, nicht in Alt+Tab, Klicks gehen hindurch, immer vorn.
            // Bewusst nicht über TopMost: Damit holt sich das Fenster beim Anzeigen den Fokus.
            p.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x8;
            return p;
        }
    }

    public void SetState(PillState state, string text)
    {
        (_state, _text) = (state, text);
        _hide.Stop();
        _frame.Enabled = state is PillState.Recording or PillState.Working;
        if (state == PillState.Recording) { Array.Clear(_bars); _ready = false; }
        if (state == PillState.Hidden) { Hide(); return; }
        if (state is PillState.Done or PillState.Error)
        {
            _hide.Interval = state == PillState.Done ? 1400 : 6000;
            _hide.Start();
        }
        Place();
        if (!Visible) Show();
        Invalidate();
    }

    private int S(float value) => (int)Math.Round(value * DeviceDpi / 96f);

    private void Place()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var bars = _state == PillState.Recording && !Waiting ? S(14 * 6 + 10) : 0;
        var maxText = Math.Min(S(520), area.Width - S(120));
        var size = TextRenderer.MeasureText(StatusText, Font, new Size(maxText, 0), TextFormatFlags.WordBreak);
        Size = new Size(size.Width + bars + S(54), Math.Max(S(40), size.Height + S(18)));
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - S(24));
        using var path = Rounded(new Rectangle(0, 0, Width, Height), S(20));
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var accent = _state switch
        {
            PillState.Recording when Waiting => Color.FromArgb(150, 150, 165),
            PillState.Recording => Color.FromArgb(255, 107, 107),
            PillState.Working => Color.FromArgb(167, 155, 255),
            PillState.Done => Color.FromArgb(94, 214, 150),
            _ => Color.FromArgb(255, 190, 92),
        };
        using var brush = new SolidBrush(accent);
        var dot = S(10);
        g.FillEllipse(brush, S(18), (Height - dot) / 2, dot, dot);

        var left = S(38);
        if (_state == PillState.Recording && !Waiting)
        {
            foreach (var level in _bars)
            {
                var height = Math.Max(S(3), (int)(level * S(24)));
                g.FillRectangle(brush, left, (Height - height) / 2, S(3), height);
                left += S(6);
            }
            left += S(10);
        }
        TextRenderer.DrawText(g, StatusText, Font, new Rectangle(left, 0, Width - left - S(12), Height), Color.White,
            TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _frame.Dispose(); _hide.Dispose(); }
        base.Dispose(disposing);
    }
}
