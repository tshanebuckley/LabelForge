using LabelForge.App.Services;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;
using LabelForge.Core.Schema;
using SkiaSharp;

var outDir = args.Length > 0 ? args[0] : "render-out";
Directory.CreateDirectory(outDir);
var today = new DateTime(2026, 12, 13);
var measurer = new SkiaTextMeasurer();
var renderer = new StripRenderer();
var tpl = Path.Combine(AppContext.BaseDirectory, "templates");
const int Dpi = 300;
var lib = new ConditionStore(Path.Combine(AppContext.BaseDirectory, "conditions")).LoadLibrary();

foreach (var (id, width, qr) in new[] { ("slide-standard", 19.05, false), ("tube-1-5ml", 12.7, true), ("calibration", 19.05, false), ("slide-organoid", 19.05, false) })
{
    var s = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, id + ".json")));
    var v = FieldValues.FromDefaults(s, lib, today);
    if (qr) v["qr"] = true;
    if (id == "slide-organoid")
    {
        v["cell_line"] = "H9"; v["organoid_type"] = "Cortical"; v["organoid_age"] = "45"; v["qr"] = true;
        var sec = v.SetRecords("panel")[0].Items("sections");
        var st = sec[0].Items("stains")[0];
        st.Values["target"] = "SOX2"; st.Values["dilution"] = "500"; st.Values["host"] = "Rabbit"; st.Values["color"] = "Red";
        var m = ConditionRecord.New(lib.Find("section")!, lib, sec);
        m.Items("stains")[0].Values["target"] = "MAP2"; m.Items("stains")[0].Values["color"] = "Green";
        sec.Add(m);
    }
    if (id == "slide-organoid")
    {
        // Infection + treatment, to see the extra lines.
        v.Disabled.Remove("virus_infection"); v.Disabled.Remove("treatment");
        var inf = v.SetRecords("virus_infection"); inf.Clear();
        var z = ConditionRecord.New(lib.Find("virus_infection")!, lib);
        z.Values["virus"] = "Zika virus"; z.Values["moi"] = "0.1"; z.Values["time"] = "3"; z.Values["date"] = "2026-11-27";
        inf.Add(z);
        var tr = v.SetRecords("treatment"); tr.Clear();
        var t = ConditionRecord.New(lib.Find("treatment")!, lib);
        var ag = t.Items("agents"); ag.Clear();
        var a1 = ConditionRecord.New(lib.Find("agent")!, lib); a1.Values["name"] = "5BVdU"; a1.Values["conc"] = "10";
        var a2 = ConditionRecord.New(lib.Find("agent")!, lib); a2.Values["name"] = "IFN-alpha"; a2.Values["conc"] = "100"; a2.Values["conc_unit"] = "U/mL";
        ag.Add(a1); ag.Add(a2); tr.Add(t);
        s.Qr!.EdgeMm = 0.3; s.Qr.GapMm = 0.4; s.Qr.SizeMm = null;
    }
    var exp = JobExpander.Expand(s, v, today, lib);
    if (!exp.Ok) throw new Exception(id + ": " + string.Join("; ", exp.Errors));
    var plan = PrintPlanner.Build(s, exp.Labels, v, width, measurer);
    foreach (var job in PrintJobBuilder.Build(plan, renderer, Dpi, 90))
    {
        // Same numbers the Brady adapter passes to PrintAsync (inches) and the simulator logs.
        var expectWidthPx = (int)Math.Round(width * Dpi / 25.4);
        if (job.ImageWidthPx != expectWidthPx) throw new Exception($"job image width {job.ImageWidthPx} px, expected {expectWidthPx}");
        if (Math.Abs(job.BitmapWidthInches - width / 25.4) > 1e-9) throw new Exception("bitmapWidth inches");
        Console.WriteLine(FormattableString.Invariant($"  job: {job.PngImages.Count} image(s) {job.ImageWidthPx}x{job.ImageHeightPx}px, PrintAsync({job.BitmapWidthInches:0.####} in, {job.LabelLengthInches:0.####} in, cut {(job.CutAfterEachStrip ? "EndOfLabel" : "EndOfJob")})"));
    }
    Console.WriteLine($"{id}: {plan.Labels.Count} labels, {plan.Strips.Count} strips, {plan.PrintedLengthMm:0.0} mm, warnings {plan.Warnings.Count}");
    foreach (var w in plan.Warnings.Distinct()) Console.WriteLine("    WARNING " + w);
    foreach (var q in plan.Labels[0].Ops.OfType<QrOp>()) Console.WriteLine(q.Text + "\n" + $"    QR {q.SizeMm:0.00} mm, {System.Text.Encoding.UTF8.GetByteCount(q.Text)} bytes, cell {LabelLayoutEngine.QrModuleMm(q.Text, q.SizeMm):0.000} mm");
    for (var i = 0; i < plan.Strips.Count; i++)
    {
        var strip = plan.Strips[i];
        using var bmp = renderer.Render(strip, Dpi);
        using var rot = StripRenderer.Rotate(bmp, 90);
        // What the printer gets: width across the tape.
        var expectW = (int)Math.Round(strip.WidthMm * Dpi / 25.4);
        var expectH = (int)Math.Round(strip.LengthMm * Dpi / 25.4);
        if (rot.Width != expectW || rot.Height != expectH) throw new Exception($"size {rot.Width}x{rot.Height}, expected {expectW}x{expectH}");
        // Pure black/white only (thermal head).
        var colors = new HashSet<uint>();
        for (var y = 0; y < bmp.Height; y += 3) for (var x = 0; x < bmp.Width; x += 3) colors.Add((uint)bmp.GetPixel(x, y));
        if (colors.Any(c => c != (uint)SKColors.White && c != (uint)SKColors.Black)) throw new Exception($"non-B/W pixels: {colors.Count} colours");
        File.WriteAllBytes(Path.Combine(outDir, $"{id}-strip{i + 1}-readable.png"), StripRenderer.ToPng(bmp));
        File.WriteAllBytes(Path.Combine(outDir, $"{id}-strip{i + 1}-as-sent.png"), StripRenderer.ToPng(rot));
        Console.WriteLine($"  strip {i + 1}: {strip.LengthMm:0.0} mm → {rot.Width}x{rot.Height} px sent, B/W ok");
    }
    // Preview (clipped text red) and the viewer's overflow picture.
    using (var prev = renderer.Render(plan.Strips[0], Dpi, showLabelOutlines: true))
        File.WriteAllBytes(Path.Combine(outDir, $"{id}-preview.png"), StripRenderer.ToPng(prev));
    using (var over = renderer.RenderWithOverflow(plan.Labels[0], 600))
        File.WriteAllBytes(Path.Combine(outDir, $"{id}-viewer.png"), StripRenderer.ToPng(over));
    foreach (var t in plan.Labels[0].Ops.OfType<TextOp>()) Console.WriteLine($"    {(t.IsClipped ? "CLIPPED " : "")}{t.Text}");
}

// M211 check: 203 dpi, prints only the middle 15.75 mm of 19.05 mm tape. Rendered as the printer would draw it,
// with the unprintable edges shaded so it's obvious what gets lost.
foreach (var (name, setup) in new (string, Action<LabelSchema>)[]
{
    ("m211-all-details", _ => { }),
    ("m211-short-qr", sc => { sc.Qr!.Content = "template"; sc.Qr.Text = "LabelForge {n} {cell_line} {date_collected}"; }),
})
{
    var lib2 = lib;
    var sc = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, "slide-organoid.json")));
    setup(sc);
    var v2 = FieldValues.FromDefaults(sc, lib2, today);
    v2["cell_line"] = "H9"; v2["organoid_type"] = "Cortical"; v2["organoid_age"] = "45";
    var st = v2.SetRecords("panel")[0].Items("sections")[0].Items("stains")[0];
    st.Values["target"] = "SOX2"; st.Values["color"] = "Red"; st.Values["dilution"] = "500"; st.Values["host"] = "Rabbit";
    var ex2 = JobExpander.Expand(sc, v2, today, lib2);
    var limits = new PrinterLimits(15.75, 203);
    var p2 = PrintPlanner.Build(sc, ex2.Labels, v2, 19.05, measurer, 12, limits);
    Console.WriteLine($"{name}: {p2.PrintedLengthMm:0.0} mm, warnings {p2.Warnings.Count}");
    foreach (var w in p2.Warnings.Distinct()) Console.WriteLine("    WARNING " + w);
    foreach (var q in p2.Labels[0].Ops.OfType<QrOp>())
        Console.WriteLine($"    QR {q.SizeMm:0.00} mm, {System.Text.Encoding.UTF8.GetByteCount(q.Text)} bytes, {LabelLayoutEngine.QrDotsPerCell(q.Text, q.SizeMm, limits)} dots/cell");
    using var bmp = renderer.Render(p2.Strips[0], 203);
    using var canvas = new SkiaSharp.SKCanvas(bmp);
    using var shade = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(255, 0, 0, 60) };
    var band = (float)((19.05 - 15.75) / 2 * 203 / 25.4);
    canvas.DrawRect(0, 0, bmp.Width, band, shade);
    canvas.DrawRect(0, bmp.Height - band, bmp.Width, band, shade);
    File.WriteAllBytes(Path.Combine(outDir, $"{name}.png"), StripRenderer.ToPng(bmp));
}

// What the printer receives, in each image coding: the share of ink must be small (a label is mostly blank), and a
// transparent background must survive the PNG round trip as transparent.
{
    var sc = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, "slide-organoid.json")));
    var v3 = FieldValues.FromDefaults(sc, lib, today);
    v3["cell_line"] = "H9"; v3["organoid_type"] = "Cortical"; v3["organoid_age"] = "45";
    var st3 = v3.SetRecords("panel")[0].Items("sections")[0].Items("stains")[0];
    st3.Values["target"] = "SOX2"; st3.Values["color"] = "Red"; st3.Values["dilution"] = "500"; st3.Values["host"] = "Rabbit";
    var p3 = PrintPlanner.Build(sc, JobExpander.Expand(sc, v3, today, lib).Labels, v3, 19.05, measurer, 12, new PrinterLimits(16.0, 203));
    foreach (var (style, _) in StripRenderer.ImageStyles.All)
    {
        var job = PrintJobBuilder.Build(p3, renderer, 203, 0, style, 16.0)[0];
        var png = job.PngImages[0];
        using var codec = SkiaSharp.SKCodec.Create(new SkiaSharp.SKMemoryStream(png));
        var info = new SkiaSharp.SKImageInfo(codec.Info.Width, codec.Info.Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul);
        using var back = new SkiaSharp.SKBitmap(info);
        codec.GetPixels(info, back.GetPixels());
        var px = back.Pixels;
        double ink = px.Count(c => c.Alpha > 127 && c.Red < 128) / (double)px.Length;
        double clear = px.Count(c => c.Alpha < 128) / (double)px.Length;
        double grey = px.Count(c => c.Red is > 20 and < 235) / (double)px.Length;
        Console.WriteLine($"image {style}: {job.ImageWidthPx}x{job.ImageHeightPx} (SDK length = {job.ImageWidthPx / (double)job.ImageHeightPx * 16.0:0.0} mm for {job.LabelLengthInches * 25.4:0.0} mm), ink {ink:P1}, transparent {clear:P1}, grey {grey:P2}, PNG alpha {codec.Info.AlphaType}");
        File.WriteAllBytes(Path.Combine(outDir, $"sent-{style}.png"), png);
        if (style == StripRenderer.ImageStyles.Standard)
        {
            var old = PrintJobBuilder.Build(p3, renderer, 203, 90, style)[0];
            Console.WriteLine($"    old 90° image {old.ImageWidthPx}x{old.ImageHeightPx}: SDK would print {old.ImageWidthPx / (double)old.ImageHeightPx * 16.0:0.0} mm long with the label squeezed to {16.0 / old.ImageHeightPx * old.ImageWidthPx:0.0}×16 mm");
        }
    }
}

// The calibration label as the M211 receives it now (0°, cut to 16 mm).
{
    var cal = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, "calibration.json")));
    var cv = FieldValues.FromDefaults(cal, lib, today);
    var cp = PrintPlanner.Build(cal, JobExpander.Expand(cal, cv, today, lib).Labels, cv, 19.05, measurer, 12, new PrinterLimits(16.0, 203));
    var cj = PrintJobBuilder.Build(cp, renderer, 203, 0, null, 16.0)[0];
    Console.WriteLine($"calibration M211: {cj.ImageWidthPx}x{cj.ImageHeightPx} px → SDK length {cj.ImageWidthPx / (double)cj.ImageHeightPx * 16.0:0.0} mm (label {cj.LabelLengthInches * 25.4:0.0} mm)");
    File.WriteAllBytes(Path.Combine(outDir, "sent-calibration-m211.png"), cj.PngImages[0]);
}

// Every image file format must decode to pure opaque white and pure black (Brady inks every pixel that isn't
// exactly 0xFFFFFFFF).
{
    var cal = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, "calibration.json")));
    var cv = FieldValues.FromDefaults(cal, lib, today);
    var cp = PrintPlanner.Build(cal, JobExpander.Expand(cal, cv, today, lib).Labels, cv, 19.05, measurer, 12, new PrinterLimits(16.0, 203));
    foreach (var (fmt, _) in StripRenderer.ImageFormats.All)
    {
        var bytes = PrintJobBuilder.StripPng(cp.Strips[0], renderer, 203, 0, null, 16.0, out var fw, out var fh, fmt);
        using var codec = SkiaSharp.SKCodec.Create(new SkiaSharp.SKMemoryStream(bytes));
        var info = new SkiaSharp.SKImageInfo(codec.Info.Width, codec.Info.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Unpremul);
        using var back = new SkiaSharp.SKBitmap(info);
        codec.GetPixels(info, back.GetPixels());
        var px = back.Pixels;
        var white = px.Count(c => (uint)c == 0xFFFFFFFF) / (double)px.Length;
        var black = px.Count(c => (uint)c == 0xFF000000) / (double)px.Length;
        Console.WriteLine($"format {fmt}: {bytes.Length} bytes, {codec.EncodedFormat} {codec.Info.ColorType}/{codec.Info.AlphaType}, exact white {white:P1}, exact black {black:P1}, other {1 - white - black:P2}");
    }
}

// The label from the first successful M211 print (H1, cortical, day 30, MAP2 red), as sent, through Brady's
// GetMonoImage rule (light and non-zero → no ink; else ink).
{
    var sc = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, "slide-organoid.json")));
    var v4 = FieldValues.FromDefaults(sc, lib, today);
    v4["cell_line"] = "H1"; v4["organoid_type"] = "Cortical"; v4["organoid_age"] = "30";
    var st4 = v4.SetRecords("panel")[0].Items("sections")[0].Items("stains")[0];
    st4.Values["target"] = "MAP2"; st4.Values["color"] = "Red"; st4.Values["dilution"] = "500"; st4.Values["host"] = "Rabbit";
    v4["qr"] = false;
    var p4 = PrintPlanner.Build(sc, JobExpander.Expand(sc, v4, today, lib).Labels, v4, 19.05, measurer, 12, new PrinterLimits(16.0, 203));
    foreach (var t in p4.Labels[0].Ops.OfType<TextOp>()) Console.WriteLine($"first print text: '{t.Text}' x {t.X:0.0} base {t.BaselineY:0.0} size {t.FontSizeMm:0.0} w {t.WidthMm:0.0}");
    Console.WriteLine("first print: " + string.Join(" | ", p4.Warnings.Concat(p4.Notes)));
    var l4 = p4.Labels[0];
    Console.WriteLine($"first print: length {l4.LengthMm:0.0} mm, QR {(l4.Ops.OfType<QrOp>().FirstOrDefault() is { } q4 ? $"{q4.SizeMm:0.0} mm at x {q4.X:0.0}, {q4.Text.Length} chars" : "none")}, cut line {l4.Ops.OfType<LineOp>().Any()}");
    var bytes = PrintJobBuilder.StripPng(p4.Strips[0], renderer, 203, 0, null, 16.0, out var w4, out var h4, StripRenderer.ImageFormats.PngRgba);
    File.WriteAllBytes(Path.Combine(outDir, "first-print-sent.png"), bytes);
    using var bm = SkiaSharp.SKBitmap.Decode(bytes);
    int inkLeft = 0, inkAll = 0;
    for (var y = 0; y < bm.Height; y++) for (var x = 0; x < bm.Width; x++)
    {
        var c = bm.GetPixel(x, y);
        var lum = (int)(0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue);
        var ink = !((sbyte)lum < 0 && (uint)c != 0);
        if (ink) { inkAll++; if (x < bm.Width / 3) inkLeft++; }
    }
    Console.WriteLine($"first print: {w4}x{h4} px, ink {inkAll} px, in the left third {inkLeft} px");
}

// Scissor guides at every label start (M211, 16 mm band), as the printer receives them.
{
    var ss = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, "slide-standard.json")));
    ss.Label.CutGuides = "line";
    var vs = FieldValues.FromDefaults(ss, lib, today);
    var ps = PrintPlanner.Build(ss, JobExpander.Expand(ss, vs, today, lib).Labels, vs, 19.05, measurer, 9, new PrinterLimits(16.0, 203), oneJob: true);
    var bytes = PrintJobBuilder.StripPng(ps.Strips[0], renderer, 203, 0, null, 16.0, out var ws, out var hs, StripRenderer.ImageFormats.PngRgba);
    File.WriteAllBytes(Path.Combine(outDir, "guides-m211.png"), bytes);
    Console.WriteLine($"guides: {ps.Strips[0].Labels.Count} labels, {ws}x{hs} px");
}

// Slides and tubes sent by labtrack, on the M211 (16 mm band, 203 dpi): one label each, details in the QR code.
foreach (var (id, file) in new[] { ("slide-tracked", "slides"), ("tube-tracked", "tubes") })
{
    var ts = SchemaJson.Parse(File.ReadAllText(Path.Combine(tpl, id + ".json")));
    var job = LabDomain.Doc.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "labtrack", file + ".txt")));
    var tv = FieldValues.FromDefaults(ts, lib, today);
    var limits = new PrinterLimits(16.0, 203);
    var labels = JobExpander.Expand(ts, tv, today, lib, job).Labels;
    foreach (var (content, name) in new[] { ("all", id), ("link", id + "-link"), ("code", id + "-code") })
    {
        ts.Qr!.Content = content;
        foreach (var l in labels) l.Link = "https://tshanebuckley.github.io/labels/l/2026-12-13/001_00000000";
        var tp = PrintPlanner.Build(ts, labels, tv, 19.05, measurer, 9, limits, oneJob: true);
        Console.WriteLine($"{name}: {tp.Labels.Count} labels, {tp.PrintedLengthMm:0} mm");
        foreach (var w in tp.Warnings.Distinct()) Console.WriteLine("    WARNING " + w);
        foreach (var q in tp.Labels.SelectMany(l => l.Ops.OfType<QrOp>()).Take(4))
            Console.WriteLine($"    QR {q.SizeMm:0.0} mm, {System.Text.Encoding.UTF8.GetByteCount(q.Text)} bytes, {LabelLayoutEngine.QrDotsPerCell(q.Text, q.SizeMm, limits)} dots/cell");
        using var bmp = renderer.Render(tp.Strips[0], 203);
        File.WriteAllBytes(Path.Combine(outDir, $"{name}.png"), StripRenderer.ToPng(bmp));
    }
}
