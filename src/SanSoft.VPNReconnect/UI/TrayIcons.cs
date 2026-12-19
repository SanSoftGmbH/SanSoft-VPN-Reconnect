using System.Drawing.Drawing2D;

namespace SanSoft.VPNReconnect.UI;

/// <summary>Zur Laufzeit gezeichnete Status-Icons (farbiger Kreis mit Symbol).</summary>
internal static class TrayIcons
{
    public static readonly Color Green = Color.FromArgb(46, 160, 67);
    public static readonly Color Orange = Color.FromArgb(230, 140, 20);
    public static readonly Color Red = Color.FromArgb(210, 50, 45);
    public static readonly Color Gray = Color.FromArgb(128, 128, 128);
    public static readonly Color Blue = Color.FromArgb(0, 120, 212);

    private enum Symbol { None, Check, Cross, Dots, Pause }

    public static Dictionary<VpnState, Icon> CreateAll()
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        return new Dictionary<VpnState, Icon>
        {
            [VpnState.Starting] = Create(size, Gray, Symbol.None),
            [VpnState.Connected] = Create(size, Green, Symbol.Check),
            [VpnState.Reconnecting] = Create(size, Orange, Symbol.Dots),
            [VpnState.Disconnected] = Create(size, Red, Symbol.Cross),
            [VpnState.Error] = Create(size, Red, Symbol.Cross),
            [VpnState.Paused] = Create(size, Gray, Symbol.Pause),
        };
    }

    public static Color ColorFor(ToastKind kind) => kind switch
    {
        ToastKind.Success => Green,
        ToastKind.Warning => Orange,
        ToastKind.Error => Red,
        _ => Blue,
    };

    public static readonly Color GlobeBlue = Color.FromArgb(0, 103, 192);

    /// <summary>
    /// Tray-Icon: blauer Netzwerk-Globus (immer gleich, damit man die App erkennt)
    /// mit einem Status-Punkt rechts unten in der Farbe des Zustands.
    /// </summary>
    private static Icon Create(int size, Color status, Symbol symbol)
    {
        using var bmp = RenderTrayBitmap(size, status, symbol);
        // Die wenigen Icons leben so lange wie die Anwendung; das Handle wird nicht freigegeben.
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static Bitmap RenderTrayBitmap(int size, Color status, Symbol symbol)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        float s = size;

        // ---- Globus ----
        var globe = new RectangleF(0.02f * s, 0.02f * s, 0.80f * s, 0.80f * s);
        using (var blue = new SolidBrush(GlobeBlue)) g.FillEllipse(blue, globe);

        float lw = Math.Max(1f, s / 16f);
        using (var white = new Pen(Color.FromArgb(235, Color.White), lw))
        using (var clip = new GraphicsPath())
        {
            clip.AddEllipse(globe);
            var oldClip = g.Clip;
            g.SetClip(clip);
            float cx = globe.X + globe.Width / 2, cy = globe.Y + globe.Height / 2;
            // Meridian (schmale Ellipse) und Äquator – bewusst wenige Linien, damit es bei 16 px kein Gitter wird
            g.DrawEllipse(white, cx - globe.Width * 0.2f, globe.Y - 1, globe.Width * 0.4f, globe.Height + 2);
            g.DrawLine(white, globe.X, cy, globe.Right, cy);
            g.Clip = oldClip;
        }

        // ---- Status-Punkt rechts unten, mit weißem Rand freigestellt ----
        float d = 0.56f * s;
        var badge = new RectangleF(s - d, s - d, d, d);
        float ring = Math.Max(1f, s / 16f);
        using (var bg = new SolidBrush(Color.White))
            g.FillEllipse(bg, badge.X - ring, badge.Y - ring, badge.Width + ring, badge.Height + ring);
        // Symbol nur, wenn der Punkt groß genug ist; bei 16 px reicht die Farbe
        DrawBadge(g, badge, status, d >= 12 ? symbol : Symbol.None);
        return bmp;
    }

    /// <summary>Für Vorschau/Tests: das Tray-Bild eines Zustands in beliebiger Größe.</summary>
    public static Bitmap RenderPreview(VpnState state, int size)
    {
        var (color, symbol) = state switch
        {
            VpnState.Connected => (Green, Symbol.Check),
            VpnState.Reconnecting => (Orange, Symbol.Dots),
            VpnState.Disconnected or VpnState.Error => (Red, Symbol.Cross),
            VpnState.Paused => (Gray, Symbol.Pause),
            _ => (Gray, Symbol.None),
        };
        return RenderTrayBitmap(size, color, symbol);
    }

    public static void DrawBadge(Graphics g, RectangleF bounds, ToastKind kind)
    {
        var symbol = kind switch
        {
            ToastKind.Success => Symbol.Check,
            ToastKind.Error => Symbol.Cross,
            ToastKind.Warning => Symbol.Dots,
            _ => Symbol.None,
        };
        DrawBadge(g, bounds, ColorFor(kind), symbol);
    }

    private static void DrawBadge(Graphics g, RectangleF b, Color fill, Symbol symbol)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Math.Min(b.Width, b.Height);
        var circle = new RectangleF(b.X + s * 0.04f, b.Y + s * 0.04f, s * 0.92f, s * 0.92f);
        using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, circle);

        float w = Math.Max(1.2f, s / 8f);
        using var pen = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        PointF P(float x, float y) => new(b.X + x * s, b.Y + y * s);

        switch (symbol)
        {
            case Symbol.Check:
                g.DrawLines(pen, new[] { P(0.28f, 0.52f), P(0.44f, 0.68f), P(0.73f, 0.36f) });
                break;
            case Symbol.Cross:
                g.DrawLine(pen, P(0.33f, 0.33f), P(0.67f, 0.67f));
                g.DrawLine(pen, P(0.67f, 0.33f), P(0.33f, 0.67f));
                break;
            case Symbol.Pause:
                g.DrawLine(pen, P(0.40f, 0.32f), P(0.40f, 0.68f));
                g.DrawLine(pen, P(0.60f, 0.32f), P(0.60f, 0.68f));
                break;
            case Symbol.Dots:
                float d = Math.Max(2f, s / 7f);
                using (var white = new SolidBrush(Color.White))
                {
                    foreach (var x in new[] { 0.28f, 0.5f, 0.72f })
                        g.FillEllipse(white, b.X + x * s - d / 2, b.Y + 0.5f * s - d / 2, d, d);
                }
                break;
        }
    }
}
