#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property Nullable=enable
#:property PublishAot=false
#:property PublishTrimmed=false

// Erzeugt src/SanSoft.VPNReconnect/app.ico (Programm- und Fenster-Icon).
// Aufruf aus dem Repo-Stammordner:  dotnet run tools/MakeAppIcon.cs
// Jede Größe wird einzeln gezeichnet, damit auch 16 px scharf bleibt.
// Motiv wie das Tray-Icon: blauer Netzwerk-Globus, dazu ein grüner Punkt mit Kreispfeil (Reconnect).

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

var outPath = args.Length > 0 ? args[0] : Path.Combine("src", "SanSoft.VPNReconnect", "app.ico");
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

var images = sizes.Select(s => (Size: s, Bitmap: Render(s))).ToList();
using (var fs = File.Create(outPath))
    WriteIco(fs, images);

// Vorschau aller Größen nebeneinander
var previewPath = args.Length > 1 ? args[1] : "docs-appicon-vorschau.png";
using (var preview = new Bitmap(sizes.Sum() + 10 * (sizes.Length + 1), 256 + 20))
using (var g = Graphics.FromImage(preview))
{
    g.Clear(Color.FromArgb(243, 243, 243));
    int x = 10;
    foreach (var (s, bmp) in images) { g.DrawImageUnscaled(bmp, x, 10); x += s + 10; }
    preview.Save(previewPath, ImageFormat.Png);
}
Console.WriteLine($"{outPath} geschrieben ({string.Join(", ", sizes)} px), Vorschau: {previewPath}");

static Bitmap Render(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.Transparent);
    float s = size;

    // ---- Globus ----
    var globe = new RectangleF(0.02f * s, 0.02f * s, 0.80f * s, 0.80f * s);
    using (var blue = new SolidBrush(Color.FromArgb(0, 103, 192))) g.FillEllipse(blue, globe);

    float lw = size >= 64 ? s / 24f : Math.Max(1f, s / 16f);
    using (var white = new Pen(Color.FromArgb(235, Color.White), lw))
    using (var clip = new GraphicsPath())
    {
        clip.AddEllipse(globe);
        g.SetClip(clip);
        float cx = globe.X + globe.Width / 2, cy = globe.Y + globe.Height / 2;
        g.DrawEllipse(white, cx - globe.Width * 0.2f, globe.Y - 1, globe.Width * 0.4f, globe.Height + 2);
        g.DrawLine(white, globe.X, cy, globe.Right, cy);
        if (size >= 32)
        {
            // ab 32 px zusätzlich zwei Breitengrade
            float dy = globe.Height * 0.25f;
            g.DrawLine(white, globe.X, cy - dy, globe.Right, cy - dy);
            g.DrawLine(white, globe.X, cy + dy, globe.Right, cy + dy);
        }
        g.ResetClip();
    }

    // ---- Badge rechts unten: grüner Punkt mit Kreispfeil ----
    float d = 0.56f * s;
    var badge = new RectangleF(s - d, s - d, d, d);
    float ring = Math.Max(1f, s / 16f);
    using (var bg = new SolidBrush(Color.White))
        g.FillEllipse(bg, badge.X - ring, badge.Y - ring, badge.Width + ring, badge.Height + ring);
    var circle = new RectangleF(badge.X + d * 0.04f, badge.Y + d * 0.04f, d * 0.92f, d * 0.92f);
    using (var green = new SolidBrush(Color.FromArgb(46, 160, 67))) g.FillEllipse(green, circle);

    if (d >= 12)
    {
        float pw = Math.Max(1.2f, d / 9f);
        float r = d * 0.24f;
        float ccx = badge.X + d / 2, ccy = badge.Y + d / 2;
        using var pen = new Pen(Color.White, pw) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
        // Bogen von 300° bis ~ 20° (im Uhrzeigersinn, 270° lang)
        const float start = -60f, sweep = 270f;
        g.DrawArc(pen, ccx - r, ccy - r, 2 * r, 2 * r, start, sweep);

        // Pfeilspitze am Bogenende, tangential im Uhrzeigersinn
        double a = (start + sweep) * Math.PI / 180;
        var tip = new PointF(ccx + r * (float)Math.Cos(a), ccy + r * (float)Math.Sin(a));
        var tangent = new PointF(-(float)Math.Sin(a), (float)Math.Cos(a));   // Bewegungsrichtung
        var normal = new PointF((float)Math.Cos(a), (float)Math.Sin(a));     // radial nach außen
        float head = Math.Max(2.5f, d * 0.20f);
        var p1 = new PointF(tip.X + tangent.X * head, tip.Y + tangent.Y * head);
        var p2 = new PointF(tip.X - tangent.X * head * 0.15f + normal.X * head, tip.Y - tangent.Y * head * 0.15f + normal.Y * head);
        var p3 = new PointF(tip.X - tangent.X * head * 0.15f - normal.X * head, tip.Y - tangent.Y * head * 0.15f - normal.Y * head);
        using var white = new SolidBrush(Color.White);
        g.FillPolygon(white, [p1, p2, p3]);
    }
    return bmp;
}

// ICO-Datei: 256 px als PNG, kleinere Größen als 32-Bit-DIB (am verträglichsten für Ressourcen-Compiler und Explorer).
static void WriteIco(Stream stream, List<(int Size, Bitmap Bitmap)> images)
{
    var payloads = images.Select(i => i.Size >= 256 ? Png(i.Bitmap) : Dib(i.Bitmap)).ToList();
    using var w = new BinaryWriter(stream);
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)images.Count);
    int offset = 6 + 16 * images.Count;
    for (int i = 0; i < images.Count; i++)
    {
        int s = images[i].Size;
        w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((ushort)1); w.Write((ushort)32);
        w.Write(payloads[i].Length); w.Write(offset);
        offset += payloads[i].Length;
    }
    foreach (var p in payloads) w.Write(p);
}

static byte[] Png(Bitmap bmp)
{
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

static byte[] Dib(Bitmap bmp)
{
    int s = bmp.Width;
    int maskStride = ((s + 31) / 32) * 4;
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    // BITMAPINFOHEADER, Höhe doppelt (Farb- + AND-Maske)
    w.Write(40); w.Write(s); w.Write(s * 2); w.Write((ushort)1); w.Write((ushort)32);
    w.Write(0); w.Write(s * s * 4 + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
    for (int y = s - 1; y >= 0; y--)
        for (int x = 0; x < s; x++)
        {
            var c = bmp.GetPixel(x, y);
            w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
        }
    for (int y = s - 1; y >= 0; y--)
    {
        var row = new byte[maskStride];
        for (int x = 0; x < s; x++)
            if (bmp.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
        w.Write(row);
    }
    return ms.ToArray();
}
