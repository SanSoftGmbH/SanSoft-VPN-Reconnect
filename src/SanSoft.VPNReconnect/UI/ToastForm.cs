namespace SanSoft.VPNReconnect.UI;

/// <summary>
/// Eigene Benachrichtigung unten rechts über der Taskleiste.
/// Nimmt keinen Fokus, blendet ein und aus, bleibt stehen solange die Maus darüber ist.
/// Eine neue Benachrichtigung ersetzt die vorige. Klick schließt sie.
/// </summary>
internal sealed class ToastForm : Form
{
    private static ToastForm? _current;

    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly Font TitleFont = new("Segoe UI", 10.5f, FontStyle.Bold);
    private static readonly Font TextFont = new("Segoe UI", 9f);
    private static readonly Font SmallFont = new("Segoe UI", 8f);

    private readonly ToastKind _kind;
    private readonly string _title;
    private readonly string _message;
    private readonly DateTime _time = DateTime.Now;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private readonly TimeSpan _holdTime;
    private DateTime _holdUntil;
    private int _phase; // 0 = einblenden, 1 = stehen, 2 = ausblenden
    private bool _hover;

    public static void ShowToast(ToastKind kind, string title, string message)
    {
        var previous = _current;
        _current = new ToastForm(kind, title, message);
        previous?.Close();
        _current.Show();
    }

    private ToastForm(ToastKind kind, string title, string message)
    {
        _kind = kind;
        _title = title;
        _message = message;
        _holdTime = TimeSpan.FromSeconds(kind == ToastKind.Error ? 12 : 7);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(38, 38, 38);
        DoubleBuffered = true;
        Opacity = 0;
        Cursor = Cursors.Hand;
        Size = new Size(LogicalToDeviceUnits(360), LogicalToDeviceUnits(104));

        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(Point.Empty);
        int margin = LogicalToDeviceUnits(12);
        Location = new Point(area.Right - Width - margin, area.Bottom - Height - margin);

        Click += (_, _) => Close();
        MouseEnter += (_, _) => _hover = true;
        MouseLeave += (_, _) => _hover = false;
        _timer.Tick += OnTick;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        switch (_phase)
        {
            case 0:
                Opacity = Math.Min(1, Opacity + 0.12);
                if (Opacity >= 1) { _phase = 1; _holdUntil = DateTime.Now + _holdTime; }
                break;
            case 1:
                if (_hover) _holdUntil = DateTime.Now + TimeSpan.FromSeconds(2);
                else if (DateTime.Now >= _holdUntil) _phase = 2;
                break;
            case 2:
                if (_hover) { Opacity = 1; _phase = 1; break; }
                Opacity -= 0.06;
                if (Opacity <= 0.01) Close();
                break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int pad = LogicalToDeviceUnits(14);
        int bar = LogicalToDeviceUnits(5);
        int badge = LogicalToDeviceUnits(28);

        using (var accent = new SolidBrush(TrayIcons.ColorFor(_kind)))
            g.FillRectangle(accent, 0, 0, bar, Height);
        using (var border = new Pen(Color.FromArgb(70, 70, 70)))
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

        TrayIcons.DrawBadge(g, new RectangleF(bar + pad, pad, badge, badge), _kind);

        int textLeft = bar + pad + badge + LogicalToDeviceUnits(12);
        int textWidth = Width - textLeft - pad;

        var header = $"{AppInfo.Name} · {_time:HH:mm}";
        TextRenderer.DrawText(g, header, SmallFont, new Rectangle(textLeft, pad - LogicalToDeviceUnits(4), textWidth, LogicalToDeviceUnits(16)),
            Color.FromArgb(160, 160, 160), TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        TextRenderer.DrawText(g, _title, TitleFont, new Rectangle(textLeft, pad + LogicalToDeviceUnits(12), textWidth, LogicalToDeviceUnits(22)),
            Color.White, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        int msgTop = pad + LogicalToDeviceUnits(36);
        TextRenderer.DrawText(g, _message, TextFont, new Rectangle(textLeft, msgTop, textWidth, Height - msgTop - LogicalToDeviceUnits(6)),
            Color.FromArgb(215, 215, 215), TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        if (_current == this) _current = null;
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
