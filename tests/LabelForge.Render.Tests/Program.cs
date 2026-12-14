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
        v["cell_line"] = "H9"; v["organoid_type"] = "Cortical"; v["organoid_age"] = "D45"; v["qr"] = true;
        var sec = v.SetRecords("panel")[0].Items("sections");
        var st = sec[0].Items("stains")[0];
        st.Values["target"] = "SOX2"; st.Values["dilution"] = "1:500"; st.Values["host"] = "Rabbit"; st.Values["color"] = "Red";
        var m = ConditionRecord.New(lib.Find("section")!, lib, sec);
        m.Items("stains")[0].Values["target"] = "MAP2"; m.Items("stains")[0].Values["color"] = "Green";
        sec.Add(m);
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
}
