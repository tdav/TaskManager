// Run from the repository root with dotnet run --file scripts/generate-icons.cs.
// Only the resulting PNGs are loaded at runtime. The other four desktop icon sets
// are exported alongside the default set for use with custom shortcuts.
#:package SkiaSharp@3.119.4
using SkiaSharp;

const string assets = "src/TaskManager/Assets/Icons";
const string output = "artifacts/icons";
Directory.CreateDirectory($"{assets}/Tray");
Directory.CreateDirectory($"{assets}/Dark");

foreach (string name in new[] { "Pulse", "Orbit", "Peaks", "Gauge", "Layers" })
{
    string folder = $"{output}/{name}";
    Directory.CreateDirectory(folder);
    using var mask = TrayMask(name);
    foreach (bool dark in new[] { false, true })
    {
        using var app = AppIcon(name, dark);
        var suffix = dark ? "-dark" : "";
        var ink = dark ? SKColors.White : SKColors.Black;
        using var tray = new SKBitmap(mask.Info);
        tray.Pixels = mask.Pixels.Select(p => ink.WithAlpha(p.Alpha)).ToArray();
        using var png = tray.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes($"{assets}/Tray/{name}{suffix}.png", png.ToArray());
        File.WriteAllBytes($"{assets}/{(dark ? "Dark/" : "")}{name}.png", Png(app, 512));

        File.WriteAllBytes($"{folder}/Tray{suffix}.png", png.ToArray());
        string file = $"{folder}/{name}{suffix}";
        File.WriteAllBytes($"{file}.png", Png(app, 1024));
        WriteIco(app, $"{file}.ico");
        WriteIcns(app, $"{file}.icns");
        if (name == "Pulse" && !dark)
        {
            File.Copy($"{file}.ico", $"{assets}/TaskManager.ico", true);
            File.Copy($"{file}.icns", $"{assets}/TaskManager.icns", true);
            File.WriteAllBytes($"{assets}/TaskManager-256.png", Png(app, 256));
        }
    }
}

// Use the same antialiased alpha for both tray colors, with geometry tuned for 16–17 pt.
static SKBitmap TrayMask(string name)
{
    using var mask = new SKBitmap(272, 272);
    using var c = new SKCanvas(mask);
    c.Clear(SKColors.Transparent);
    c.Scale(mask.Width / 100f);
    using var ink = Paint("000000", 9);
    switch (name)
    {
        case "Pulse":
            Draw(c, "M7 52 H24 L37 13 L57 86 L70 37 L78 52 H93", ink);
            break;
        case "Orbit":
            c.Translate(0, 4);
            c.RotateDegrees(-34, 50, 50);
            ink.StrokeWidth = 8;
            c.DrawOval(50, 50, 50, 20, ink);
            ink.Style = SKPaintStyle.Fill;
            c.DrawCircle(50, 50, 10, ink);
            c.DrawCircle(63, 11, 8, ink);
            break;
        case "Peaks":
            ink.StrokeWidth = 11;
            int[] levels = [10, 26, 39, 17, 28];
            for (int i = 0; i < levels.Length; i++)
            {
                float half = levels[i];
                c.DrawLine(11 + 19.5f*i, 50-half, 11 + 19.5f*i, 50+half, ink);
            }
            break;
        case "Gauge":
            c.DrawArc(new(8, 13, 92, 97), 148, 244, false, ink);
            Draw(c, "M50 58 L69 37 M32 82 H68", ink);
            ink.Style = SKPaintStyle.Fill;
            c.DrawCircle(50, 58, 10, ink);
            break;
        case "Layers":
            ink.StrokeWidth = 8;
            Draw(c, "M50 9 L93 30 L50 51 L7 30 Z M7 50 L50 71 L93 50 M7 70 L50 91 L93 70", ink);
            break;
    }
    return Scale(mask, 34);
}

static SKBitmap AppIcon(string name, bool dark)
{
    var bitmap = new SKBitmap(1024, 1024);
    using var c = new SKCanvas(bitmap);
    c.Clear(SKColors.Transparent);
    c.Scale(bitmap.Width / 100f);
    // Continuous corners and a narrow glass rim, with space for the macOS icon shadow.
    using var tile = SKPath.ParseSvgPathData("M50 9 C68 9 77 9 84 16 C91 23 91 32 91 50 C91 68 91 77 84 84 C77 91 68 91 50 91 C32 91 23 91 16 84 C9 77 9 68 9 50 C9 32 9 23 16 16 C23 9 32 9 50 9Z");
    var (top, middle, bottom, light, accent) = name switch
    {
        "Pulse"  => ("12CEBC", "0088AE", "0C337B", "8FFFF1", "03FFBE"),
        "Orbit"  => ("8A85FF", "6442D7", "320B86", "FFCEFF", "B995FF"),
        "Peaks"  => ("5EAEFF", "3259EB", "182797", "96FEF9", "51BCFF"),
        "Gauge"  => ("FFBF50", "FC601E", "C01B36", "FFF594", "FF9150"),
        "Layers" => ("FD81AB", "CE319E", "6425AB", "FFDFAF", "FF649D"),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
    c.Translate(0, 2);
    using (var shadow = Paint("42031124", blur: 2.1f)) c.DrawPath(tile, shadow);
    c.Translate(0, -2);
    c.ClipPath(tile, antialias: true);
    using (var fill = dark ? Gradient(20, 6, 70, 90, "20273C", "080E1D", "17192B")
                           : Gradient(24, 6, 65, 90, top, middle, bottom))
        c.DrawPaint(fill);
    Glow(c, 22, 12, 57, dark ? "65" + middle : "9F" + light);
    Glow(c, 80, 86, 47, (dark ? "66" : "9F") + accent);

    switch (name)
    {
        case "Pulse":
            using (var grid = Paint("26C5F9FF", .42f))
                for (int i = 10; i < 100; i += 10)
                {
                    c.DrawLine(i, 0, i, 100, grid);
                    c.DrawLine(0, i, 100, i, grid);
                }
            const string pulse = "M18 52 H32 L41 25 L55 75 L64 41 L70 52 H82";
            using (var glow = Paint(dark ? "EF00FFC0" : "85063466", 8, 5)) Draw(c, pulse, glow);
            using (var line = Gradient(25, 25, 72, 75, dark ? "DBFFFF" : "FFFFFF", dark ? "39FFCB" : "F3FFFF", light))
            {
                Stroke(line, 7);
                Draw(c, pulse, line);
            }
            break;
        case "Orbit":
            c.Save();
            c.RotateDegrees(-34, 50, 50);
            var ring = new SKRect(13, 36, 87, 64);
            using (var band = Gradient(15, 50, 82, 47, "FFABFD", "F9FFFF", "A9EBFF"))
            {
                Stroke(band, 5);
                c.DrawArc(ring, 180, 180, false, band);
                using (var sphere = Paint("FFFFFF"))
                {
                    sphere.Shader = SKShader.CreateRadialGradient(new(45, 36), 35,
                        [C("FFF2FC"), C("FF8DD4"), C("A63FDF"), C("3211A6")], null, SKShaderTileMode.Clamp);
                    c.DrawCircle(50, 50, 22, sphere);
                }
                c.DrawArc(ring, 0, 180, false, band);
            }
            c.Restore();
            Glow(c, 69, 25, 12, "BFFFFFFF");
            using (var dot = Paint("FFFFFF")) c.DrawCircle(69, 25, 4, dot);
            break;
        case "Peaks":
            foreach (var (x, half, color) in new[] { (24, 7, "A4ECFF"), (37, 17, "56FAF9"),
                     (50, 25, "34FFBD"), (63, 11, "86FDEC"), (76, 18, "BADBFF") })
            {
                using var bar = Gradient(x, 50-half, x, 50+half, "FFFFFF", color);
                using var shadow = Paint(dark ? "60"+color : "40001483", 10, 3);
                c.DrawLine(x, 50-half, x, 52+half, shadow);
                Stroke(bar, 8);
                c.DrawLine(x, 50-half, x, 50+half, bar);
            }
            break;
        case "Gauge":
            using (var arc = Gradient(21, 50, 78, 50, "FFFFFF", "FFF6BA", "FFCC5A"))
            using (var needle = Paint("FFFFFF"))
            {
                Stroke(arc, 7);
                c.DrawArc(new(21, 24, 79, 82), 149, 242, false, arc);
                for (int i = 0; i < 5; i++)
                {
                    c.Save();
                    c.RotateDegrees(-90 + i*45, 50, 53);
                    if (i != 3) c.DrawCircle(50, 34, 1.9f, needle);
                    c.Restore();
                }
                Draw(c, "M46 51 L64 37 Q66 36 65 39 L55 58Z", needle);
                c.DrawCircle(50, 55, 6, needle);
                Stroke(needle, 5);
                c.DrawLine(40, 74, 60, 74, needle);
            }
            break;
        case "Layers":
            foreach (var (dy, start, end) in new[] { (28, "F359FD", "905DFF"), (14, "FFF6DE", "FF829C"), (0, "FFFFFF", "FFE6B2") })
            {
                c.Save();
                c.Translate(0, dy);
                const string layer = "M46 22 Q50 20 54 22 L80 34 Q84 36 80 38 L54 50 Q50 52 46 50 L20 38 Q16 36 20 34Z";
                using var shadow = Paint("8045095D", blur: 3);
                Draw(c, layer, shadow);
                using var plane = Gradient(43, 24, 52, 50, start, end);
                Draw(c, layer, plane);
                c.Restore();
            }
            break;
    }
    using (var rim = Gradient(16, 8, 78, 92, "DBFFFFFF", "20FFFFFF", "60FFFFFF", "20001038"))
    {
        Stroke(rim, 2.8f);
        c.DrawPath(tile, rim);
    }
    return bitmap;
}

static SKColor C(string hex) => SKColor.Parse(hex);

static void Draw(SKCanvas c, string data, SKPaint p)
{
    using var path = SKPath.ParseSvgPathData(data);
    c.DrawPath(path, p);
}

static void Stroke(SKPaint p, float width)
{
    p.Style = SKPaintStyle.Stroke;
    p.StrokeCap = SKStrokeCap.Round;
    p.StrokeJoin = SKStrokeJoin.Round;
    p.StrokeWidth = width;
}

static SKPaint Paint(string color, float width = 0, float blur = 0)
{
    var p = new SKPaint { IsAntialias = true, Color = C(color) };
    if (width > 0) Stroke(p, width);
    if (blur > 0) p.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur);
    return p;
}

static SKPaint Gradient(float x, float y, float x2, float y2, params string[] colors) =>
    new() { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new(x,y), new(x2,y2),
        colors.Select(C).ToArray(), null, SKShaderTileMode.Clamp) };

static void Glow(SKCanvas c, float x, float y, float radius, string color)
{
    using var light = Paint("FFFFFF");
    light.Shader = SKShader.CreateRadialGradient(new(x, y), radius,
        [C(color), C(color).WithAlpha(0)], null, SKShaderTileMode.Clamp);
    c.DrawPaint(light);
}

static SKBitmap Scale(SKBitmap source, int size) =>
    source.Resize(new SKImageInfo(size, size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

static byte[] Png(SKBitmap source, int size)
{
    using var scaled = Scale(source, size);
    using var data = scaled.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

static void WriteIco(SKBitmap app, string file)
{
    int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
    var frames = sizes.Select(size => Png(app, size)).ToArray();
    using var writer = new BinaryWriter(File.Create(file));
    writer.Write((short)0);
    writer.Write((short)1);
    writer.Write((short)sizes.Length);
    int offset = 6 + sizes.Length*16;
    for (int i = 0; i < sizes.Length; i++)
    {
        writer.Write((byte)sizes[i]);
        writer.Write((byte)sizes[i]);
        writer.Write((short)0);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(frames[i].Length);
        writer.Write(offset);
        offset += frames[i].Length;
    }
    foreach (var frame in frames) writer.Write(frame);
}

static void WriteIcns(SKBitmap app, string file)
{
    var reps = new Dictionary<string, int> { ["icp4"] = 16, ["icp5"] = 32, ["ic07"] = 128, ["ic08"] = 256,
        ["ic09"] = 512, ["ic11"] = 32, ["ic12"] = 64, ["ic13"] = 256, ["ic14"] = 512, ["ic10"] = 1024 };
    using var stream = File.Create(file);
    void Chunk(string type, int length)
    {
        stream.Write(System.Text.Encoding.ASCII.GetBytes(type));
        Span<byte> bytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes, length);
        stream.Write(bytes);
    }
    Chunk("icns", 0);
    foreach (var (type, size) in reps)
    {
        var frame = Png(app, size);
        Chunk(type, frame.Length + 8);
        stream.Write(frame);
    }
    stream.Position = 0;
    Chunk("icns", (int)stream.Length);
}
