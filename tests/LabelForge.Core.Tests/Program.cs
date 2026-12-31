using System.Text.Json;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Layout;
using LabelForge.Core.Schema;
using LabelForge.Core.Text;
using LabDomain;

var today = new DateTime(2026, 12, 13);
var measurer = new ApproxMeasurer();
var tplDir = Path.Combine(AppContext.BaseDirectory, "templates");
var lib = new ConditionStore(Path.Combine(AppContext.BaseDirectory, "conditions")).LoadLibrary();
LabelSchema Load(string id) => SchemaJson.Parse(File.ReadAllText(Path.Combine(tplDir, id + ".json")));
int failed = 0, passed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"  PASS  {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.Message}"); }
}
void Eq<T>(T expected, T actual, string what = "") { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected <{expected}> got <{actual}>"); }
bool Throws(Action a) { try { a(); return false; } catch { return true; } }
void True(bool c, string what) { if (!c) throw new Exception(what); }

Console.WriteLine("LabelForge.Core tests");

Test("bundled templates are valid", () =>
{
    foreach (var f in Directory.GetFiles(tplDir, "*.json"))
    {
        var r = SchemaValidator.Validate(SchemaJson.Parse(File.ReadAllText(f)), lib);
        True(r.IsValid, $"{Path.GetFileName(f)}: {r}");
    }
});

Test("slide: conditions x replicates with running number", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Ok, string.Join(";", r.Errors));
    Eq(6, r.Labels.Count, "count (2 treatments x 3 replicates)");
    var first = TemplateString.Render(s.Lines[0].Text, r.Labels[0].Vars);
    var last = TemplateString.Render(s.Lines[1].Text, r.Labels[^1].Vars);
    Eq("PRJ #001", first, "line1");
    Eq("Drug A R3", last.Trim(), "line2 last");
    Eq("26-12-13 H&E", TemplateString.Render(s.Lines[2].Text, r.Labels[0].Vars), "date line");
    Eq("Veh R1 ", TemplateString.Render(s.Lines[1].Text, r.Labels[0].Vars), "short form, tissue removed");
});

Test("counter start from field and step", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    v["start"] = 41; s.Repeat.Counter!.Step = 2;
    var r = JobExpander.Expand(s, v, today, lib);
    Eq("PRJ #051", TemplateString.Render(s.Lines[0].Text, r.Labels[^1].Vars));
});

Test("tube: 2 cond x 4 tp x 1 rep, cut per condition", () =>
{
    var s = Load("tube-1-5ml");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib);
    Eq(8, r.Labels.Count);
    var plan = PrintPlanner.Build(s, r.Labels, v, 12.7, measurer);
    Eq(2, plan.Strips.Count, "strips");
    Eq(4, plan.Strips[0].Labels.Count, "labels in strip 1");
    Eq(1, plan.JobGroups().Count, "near-equal strips padded into one job");
    var noPad = PrintPlanner.Build(s, r.Labels, v, 12.7, measurer, leaderMmPerJob: 0);
    True(noPad.PrintedLengthMm <= plan.PrintedLengthMm, "padding only adds tape");
    True(plan.Labels.All(l => l.LengthMm <= 28 && l.LengthMm >= 8), "lengths within limits");
});

Test("qr only when bool field is on", () =>
{
    var s = Load("tube-1-5ml");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib);
    var off = PrintPlanner.Build(s, r.Labels, v, 12.7, measurer);
    True(!off.Labels[0].Ops.OfType<QrOp>().Any(), "no qr");
    v["qr"] = true;
    var on = PrintPlanner.Build(s, r.Labels, v, 12.7, measurer);
    var qr = on.Labels[0].Ops.OfType<QrOp>().Single();
    Eq("S001|WT|0h||1|2026-12-13", qr.Text);
    True(on.Labels[0].LengthMm > off.Labels[0].LengthMm, "qr makes label longer");
});

Test("auto length grows with text, clamps at min and max", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    v["project"] = "A"; v["treatment"] = new List<string> { "C" }; v["replicates"] = 1; v.Disabled.Add("stain");
    var shortPlan = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    s.Lines = new() { new LineDef { Text = "{cond}" } };   // a single 1-character line
    shortPlan = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    Eq(10.0, shortPlan.Labels[0].LengthMm, "min clamp");
    s = Load("slide-standard");
    v["project"] = "VERYLONGPROJ"; v["treatment"] = new List<string> { "Condition XYZ" };
    var longPlan = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    True(longPlan.Labels[0].LengthMm <= 24.0, "max clamp");
    True(longPlan.Labels[0].Ops.OfType<TextOp>().All(t => t.X + t.WidthMm <= 24.0 - 0.8 + 1e-6), "text inside margins");
});

Test("text too long for max length shrinks, then warns", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    v["treatment"] = new List<string> { "Medium-long" };
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    True(p.Warnings.Count == 0 && p.Labels.All(l => l.LengthMm <= 24), "fits by shrinking, no warning");
    var tdef = lib.Find("treatment_simple")!; var oldMax = tdef.MaxLength; tdef.MaxLength = null;
    v["treatment"] = new List<string> { "An extremely long condition name that cannot possibly fit" };
    p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    tdef.MaxLength = oldMax;
    True(p.Warnings.Any(w => w.Contains("doesn't fit")), "warns");
});

Test("uniform length makes all labels equal", () =>
{
    var s = Load("tube-1-5ml"); s.Label.UniformLength = true;
    var v = FieldValues.FromDefaults(s, lib, today);
    var plan = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 12.7, measurer);
    Eq(1, plan.Labels.Select(l => l.LengthMm).Distinct().Count(), "distinct lengths");
});

Test("fixed length and calibration", () =>
{
    var s = Load("calibration");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib);
    Eq(1, r.Labels.Count);
    var plan = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    Eq(30.0, plan.Strips.Single().LengthMm);
    var center = plan.Labels[0].Ops.OfType<TextOp>().First();
    True(Math.Abs(center.X + center.WidthMm / 2 - 15) < 0.01, "centered");
});

Test("strips: none = one strip; each = one per label; split at maxStrip", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    var recs = JobExpander.Expand(s, v, today, lib).Labels;
    Eq(1, PrintPlanner.Build(s, recs, v, 19.05, measurer).Strips.Count, "none");
    s.Label.CutBetween = "each";
    Eq(6, PrintPlanner.Build(s, recs, v, 19.05, measurer).Strips.Count, "each");
    s.Label.CutBetween = "none"; s.Label.MaxStripMm = 50;
    var p = PrintPlanner.Build(s, recs, v, 19.05, measurer);
    True(p.Strips.All(x => x.LengthMm <= 50), "max strip");
    True(p.Strips.Count > 1, "split");
});

Test("cut guides at the start of every label, the first one too, inside the printable band", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    s.Label.CutGuides = "ticks";
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    var n = p.Strips[0].Labels.Count;
    Eq(n * 2, p.Strips[0].Ops.OfType<LineOp>().Count(), "2 ticks per label start");

    s.Label.CutGuides = "line";
    var m = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer, 9, new PrinterLimits(16.0, 203));
    var strip = m.Strips[0];
    var dashed = strip.Ops.OfType<LineOp>().Where(o => o.DashMm > 0).ToList();
    Eq(strip.Labels.Count, dashed.Count, "a dashed line at each label start");
    True(dashed[0].X1 > 0 && dashed[0].X1 < 0.5, "the first one just inside the strip (marks where to trim the lead)");
    var band = (19.05 - 16.0) / 2;
    True(strip.Ops.OfType<LineOp>().All(o => Math.Min(o.Y1, o.Y2) >= band - 1e-6 && Math.Max(o.Y1, o.Y2) <= 19.05 - band + 1e-6), "all marks inside the 16 mm band");
});

Test("tape estimate beats one-job-per-label", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    var ours = p.EstimatedTapeMm(15);
    var naive = p.NaiveTapeMm(25, 15);
    Console.WriteLine($"        slide x6: printed {p.PrintedLengthMm:0} mm, est {ours:0} mm vs naive {naive:0} mm");
    True(ours < naive, "saves tape");
});

Test("schema errors are caught", () =>
{
    var s = Load("slide-standard");
    s.Lines.Add(new LineDef { Text = "{nope} {oops" });
    s.Label.CutBetween = "zzz";
    s.Repeat.Axes.Add(new AxisDef { Name = "project", Values = new() { "x" } });
    var r = SchemaValidator.Validate(s);
    True(r.Errors.Any(e => e.Contains("'{nope}'")), "unknown placeholder");
    True(r.Errors.Any(e => e.Contains("Unclosed")), "syntax");
    True(r.Errors.Any(e => e.Contains("cutBetween")), "cutBetween");
    True(r.Errors.Any(e => e.Contains("clashes")), "clash");
});

Test("value errors are caught before printing", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    v["replicates"] = 999; v["treatment"] = new List<string>(); v["project"] = "";
    var r = JobExpander.Expand(s, v, today, lib);
    True(!r.Ok, "should fail");
    True(r.Errors.Count >= 3, string.Join(" | ", r.Errors));
});

Test("label ceiling stops runaway jobs", () =>
{
    var s = Load("slide-standard");
    s.Fields.First(f => f.Key == "replicates").Max = null;
    var v = FieldValues.FromDefaults(s, lib, today);
    v["replicates"] = 5000;
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Errors.Any(e => e.Contains("limit")), string.Join(";", r.Errors));
});

Test("placeholder formats, filters, escapes", () =>
{
    var vars = new Dictionary<string, VarValue> { ["a"] = new(7), ["b"] = new("wt"), ["d"] = new(today) };
    Eq("007 WT {x} 13.12.26", TemplateString.Render("{a:000} {b|upper} {{x}} {d:dd.MM.yy}", vars));
});

Test("store: save, list, load, unique id; save-as-template round trip", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "lf-test-" + Guid.NewGuid());
    var store = new SchemaStore(dir);
    var s = Load("tube-1-5ml");
    var v = FieldValues.FromDefaults(s, lib, today);
    v["genotype"] = new List<string> { "Mut1", "Mut2", "Mut3" }; v["reps"] = 2;

    var copy = SchemaJson.Clone(s);
    copy.Id = store.UniqueId("tube-1-5ml"); copy.Name = "Tubes - mutant screen";
    foreach (var f in copy.Fields) f.Default = FieldValues.ToDefaultNode(f, v[f.Key]);
    v.ApplyToConditionRefs(copy);
    True(store.Save(copy).IsValid, "save");
    Eq("tube-1-5ml", copy.Id, "first id free");
    Eq("tube-1-5ml-2", store.UniqueId("tube-1-5ml"), "next id");

    var loaded = store.Load(copy.Id);
    var lv = FieldValues.FromDefaults(loaded, lib, today);
    Eq(3 * 4 * 2, JobExpander.Expand(loaded, lv, today, lib).Labels.Count, "expanded from saved defaults");
    Eq(1, store.List().Count);
    Directory.Delete(dir, true);
});

Test("condition library: built-ins valid, options as strings or objects round-trip", () =>
{
    foreach (var c in lib.All) True(ConditionValidator.Validate(c).IsValid, c.Id + ": " + ConditionValidator.Validate(c));
    var t = lib.Find("treatment_simple")!;
    Eq("Veh", t.ShortFor("Vehicle")); Eq("Drug A", t.ShortFor("Drug A")); Eq("Custom", t.ShortFor("Custom"));
    var again = ConditionStore.Parse(ConditionStore.Serialize(t));
    Eq(t.Options.Count, again.Options.Count); Eq("Veh", again.ShortFor("Vehicle"));
});

Test("set conditions multiply, singles don't; order follows the template", () =>
{
    var s = Load("tube-1-5ml");
    var v = FieldValues.FromDefaults(s, lib, today);
    v.Disabled.Remove("treatment");
    v["treatment"] = new List<string> { "Vehicle", "Drug B" };
    var r = JobExpander.Expand(s, v, today, lib);
    Eq(2 * 4 * 2, r.Labels.Count, "genotype x timepoint x treatment");
    Eq("WT 0h Veh", TemplateString.Render(s.Lines[1].Text, r.Labels[0].Vars), "first");
    Eq("WT 0h Drug B", TemplateString.Render(s.Lines[1].Text, r.Labels[1].Vars), "innermost set changes fastest");
});

Test("removed optional condition contributes nothing and leaves no double spaces", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    v.Disabled.Add("stain");
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    var texts = p.Labels[0].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    True(texts.Contains("26-12-13") && texts.All(t => !t.Contains("  ")), string.Join(" | ", texts));
});

Test("condition errors are reported against the condition", () =>
{
    var s = Load("slide-standard");
    var v = FieldValues.FromDefaults(s, lib, today);
    v["treatment"] = new List<string>(); v["stain"] = "";
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.FieldErrors.ContainsKey("treatment") && r.FieldErrors.ContainsKey("stain"), string.Join(";", r.Errors));
    var sex = Load("slide-standard");
    sex.Conditions.Add(new ConditionRef { Ref = "sex" });
    var v2 = FieldValues.FromDefaults(sex, lib, today);
    v2["sex"] = new List<string> { "Female", "Other" };
    var r2 = JobExpander.Expand(sex, v2, today, lib);
    True(r2.FieldErrors.TryGetValue("sex", out var m) && m.Contains("allowed"), "closed dropdown rejects custom values");
});

Test("template referring to a missing condition fails clearly", () =>
{
    var s = Load("slide-standard");
    s.Conditions.Add(new ConditionRef { Ref = "nonexistent" });
    True(!SchemaValidator.Validate(s, lib).IsValid, "validator");
    var r = JobExpander.Expand(s, FieldValues.FromDefaults(s, lib, today), today, lib);
    True(r.FieldErrors.ContainsKey("nonexistent"), "expander");
});

// ---------- multi-field conditions (organoid slides) ----------
FieldValues Organoid(LabelSchema s)
{
    var v = FieldValues.FromDefaults(s, lib, today);
    v["cell_line"] = "H9"; v["organoid_type"] = "Cortical"; v["organoid_age"] = "45";
    var panel = v.SetRecords("panel")[0];
    var sections = panel.Items("sections");
    var left = sections[0];
    left.Values["position"] = "Left";
    var stains = left.Items("stains");
    stains[0].Values["target"] = "SOX2"; stains[0].Values["dilution"] = "500"; stains[0].Values["host"] = "Rabbit"; stains[0].Values["color"] = "Red";
    var pax6 = ConditionRecord.New(lib.Find("antibody_stain")!, lib);
    pax6.Values["target"] = "PAX6"; pax6.Values["dilution"] = "1:200"; pax6.Values["host"] = "Mouse"; pax6.Values["color"] = "Green";
    stains.Add(pax6);
    var mid = ConditionRecord.New(lib.Find("section")!, lib, sections);
    Eq("Middle", mid.Text("position"), "next free position");
    mid.Items("stains")[0].Values["target"] = "MAP2"; mid.Items("stains")[0].Values["color"] = "Far red";
    sections.Add(mid);
    return v;
}

Test("condition library references resolve and nest without loops", () =>
{
    Eq(0, lib.ReferenceProblems().Count, string.Join("; ", lib.ReferenceProblems()));
    Eq("SOX2-Red", RecordRenderer.Tidy("SOX2-Red"));
    Eq("SOX2", RecordRenderer.Tidy("SOX2-"), "dangling separator dropped");
});

Test("organoid slide: one line per section, stains joined with |", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Ok, string.Join("; ", r.Errors));
    Eq(1, r.Labels.Count);
    var p = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var texts = p.Labels[0].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    Eq("#001 26-12-13 | H9 Ctx d45 | L: SOX2-R|PAX6-G | M: MAP2-FR", string.Join(" | ", texts));
});

Test("switched-off lines disappear; the QR code still has every detail", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v.HiddenLines.Add("sample");
    v["qr"] = true;
    s.Qr!.Placement = "inline"; s.Qr.SizeMm = 12; // this test checks spacing beside the text
    var r = JobExpander.Expand(s, v, today, lib);
    var p = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var texts = p.Labels[0].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    True(!texts.Contains("H9 Ctx d45"), "sample line hidden");
    var qr = p.Labels[0].Ops.OfType<QrOp>().Single();
    foreach (var expected in new[] { "cell_line = H9", "organoid_type = Cortical", "SOX2 1:500 Rabbit Red", "PAX6 1:200 Mouse Green", "n = 001", "date_collected = 2026-12-13", "date_sectioned = 2026-12-13", "organoid_age = day 45" })
        True(qr.Text.Contains(expected), $"QR missing '{expected}':\n{qr.Text}");
    True(!LabelLayoutEngine.LooksLikeLink(qr.Text), "QR text must not start like a link: " + qr.Text.Split('\n')[0]);
    True(LabelLayoutEngine.LooksLikeLink("template: x") && !LabelLayoutEngine.LooksLikeLink("https://x") && !LabelLayoutEngine.LooksLikeLink("S001|WT"), "link detection");
    Eq(12.0, qr.SizeMm, "QR size from template");
    var g = s.Label;
    Eq(g.MarginMm, qr.X, "QR starts at the label margin");
    var firstText = p.Labels[0].Ops.OfType<TextOp>().Min(t => t.X);
    Eq(Math.Round(qr.X + qr.SizeMm + g.MarginMm, 3), Math.Round(firstText, 3), "gap QR→text equals the margin");
});

Test("two panels x 2 slides: panels multiply, numbering runs on", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v["slides"] = 2;
    var p2 = v.SetRecords("panel")[0].Clone();
    p2.Values["name"] = "Ctrl";
    p2.Items("sections").RemoveAt(1);
    p2.Items("sections")[0].Items("stains").RemoveAt(1);
    v.SetRecords("panel").Add(p2);
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Ok, string.Join("; ", r.Errors));
    Eq(4, r.Labels.Count);
    var p = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var last = p.Labels[3].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    Eq("#004 26-12-13 | H9 Ctx d45 | L: SOX2-R", string.Join(" | ", last));
});

Test("numbers: prefixes on the label and in the QR code, non-numbers rejected", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v["organoid_age"] = "45 days";
    True(JobExpander.Expand(s, v, today, lib).FieldErrors.TryGetValue("organoid_age", out var e) && e.Contains("number"), "age must be a number");
    v["organoid_age"] = "45";
    v.SetRecords("panel")[0].Items("sections")[0].Items("stains")[0].Values["dilution"] = "1:x";
    True(!JobExpander.Expand(s, v, today, lib).Ok, "dilution must be a number");
    v.SetRecords("panel")[0].Items("sections")[0].Items("stains")[0].Values["dilution"] = "1:250"; // already prefixed is fine
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Ok, string.Join("; ", r.Errors));
    True(r.Labels[0].AllData.Contains("SOX2 1:250 Rabbit Red") && !r.Labels[0].AllData.Contains("1:1:"), r.Labels[0].AllData);
});

Test("per-line style: bigger line, own font; block still fits the tape", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    var before = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer).Labels[0].Ops.OfType<TextOp>().ToList();
    s.Lines[0].Scale = 1.5; s.Lines[0].Font = "mono";
    var after = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer).Labels[0].Ops.OfType<TextOp>().ToList();
    True(after[0].FontSizeMm > before[0].FontSizeMm, "first line bigger");
    Eq("mono", after[0].Font); Eq("condensed", after[1].Font);
    var inner = 19.05 - 2 * s.Label.MarginMm;
    True(after.Sum(t => t.FontSizeMm * s.Label.LineSpacing) <= inner + 1e-6, "fits across the tape");
});

Test("record rules: required fields, unique positions, max sections", () =>
{
    var s = Load("slide-organoid");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.FieldErrors.TryGetValue("panel", out var m) && m.Contains("Target protein"), "empty default stain flagged: " + string.Join("; ", r.Errors));
    var v2 = Organoid(s);
    v2.SetRecords("panel")[0].Items("sections")[1].Values["position"] = "Left";
    True(JobExpander.Expand(s, v2, today, lib).Errors.Any(e => e.Contains("same position")), "duplicate L");
    var v3 = Organoid(s);
    var secs = v3.SetRecords("panel")[0].Items("sections");
    secs.Add(secs[0].Clone()); secs.Add(secs[0].Clone());
    True(JobExpander.Expand(s, v3, today, lib).Errors.Any(e => e.Contains("at most 3")), "4 sections rejected");
});

Test("multi-field values survive save-as-template", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v.HiddenLines.Add("sample");
    var copy = SchemaJson.Clone(s);
    v.ApplyToConditionRefs(copy);
    var reloaded = SchemaJson.Parse(SchemaJson.Serialize(copy));
    var v2 = FieldValues.FromDefaults(reloaded, lib, today);
    Eq("PAX6", v2.SetRecords("panel")[0].Items("sections")[0].Items("stains")[1].Text("target"));
    True(v2.HiddenLines.Contains("sample"), "hidden line remembered");
    True(SchemaValidator.Validate(reloaded, lib).IsValid, SchemaValidator.Validate(reloaded, lib).ToString());
});

Test("forEach and dotted placeholders are validated against the library", () =>
{
    var s = Load("slide-organoid");
    s.Lines.Add(new LineDef { ForEach = "panel.nope", Text = "{x}" });
    s.Lines.Add(new LineDef { Text = "{panel.name} {panel.bogus}" });
    var r = SchemaValidator.Validate(s, lib);
    True(r.Errors.Any(e => e.Contains("panel.nope")), r.ToString());
    True(r.Errors.Any(e => e.Contains("panel.bogus")) && !r.Errors.Any(e => e.Contains("'{panel.name}'")), r.ToString());
});


Test("dates: collection date printed, sectioning date in the QR code and an optional line", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v["date_collected"] = new DateTime(2026, 10, 30);
    v["date_sectioned"] = new DateTime(2026, 12, 1);
    v["qr"] = true;
    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Ok, string.Join("; ", r.Errors));
    var p = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var texts = p.Labels[0].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    Eq("#001 26-10-30", texts[0]);
    True(!texts.Any(t => t.StartsWith("Sect")), "sectioned line is off by default");
    var qr = p.Labels[0].Ops.OfType<QrOp>().Single().Text;
    True(qr.Contains("date_sectioned = 2026-12-01") && qr.Contains("date_collected = 2026-10-30"), qr);
    v.HiddenLines.Remove("sectioned");
    p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    True(p.Labels[0].Ops.OfType<TextOp>().Any(t => t.Text == "Sect 26-12-01"), "sectioned line when switched on");
});

Test("infections and treatments: optional sets that multiply; units and dates", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    var r0 = JobExpander.Expand(s, v, today, lib);
    True(r0.Ok && r0.Labels.Count == 1, "optional conditions off by default");

    v.Disabled.Remove("virus_infection");
    v.Disabled.Remove("treatment");
    var inf = v.SetRecords("virus_infection");
    inf.Clear();
    var zika = ConditionRecord.New(lib.Find("virus_infection")!, lib);
    zika.Values["virus"] = "Zika virus"; zika.Values["strain"] = "PRV"; zika.Values["moi"] = "0.1";
    zika.Values["time"] = "3"; zika.Values["date"] = "2026-11-27";
    var mock = ConditionRecord.New(lib.Find("virus_infection")!, lib);
    mock.Values["virus"] = "Mock"; mock.Values["time"] = "72"; mock.Values["time_unit"] = "hours post infection";
    inf.Add(zika); inf.Add(mock);

    var tr = v.SetRecords("treatment");
    tr.Clear();
    var combo = ConditionRecord.New(lib.Find("treatment")!, lib);
    var agents = combo.Items("agents");
    agents.Clear();
    var a1 = ConditionRecord.New(lib.Find("agent")!, lib); a1.Values["name"] = "5BVdU"; a1.Values["conc"] = "10";
    var a2 = ConditionRecord.New(lib.Find("agent")!, lib); a2.Values["name"] = "IFN-alpha"; a2.Values["conc"] = "100"; a2.Values["conc_unit"] = "U/mL";
    agents.Add(a1); agents.Add(a2);
    combo.Values["applied"] = "2026-11-28"; combo.Values["withdrawn"] = "2026-11-30";
    combo.Values["withdrawal"] = "1"; combo.Values["withdrawal_unit"] = "days withdrawal";
    tr.Add(combo);
    v["qr"] = true;

    var r = JobExpander.Expand(s, v, today, lib);
    True(r.Ok, string.Join("; ", r.Errors));
    Eq(2, r.Labels.Count, "2 infections x 1 treatment");
    var p = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var first = p.Labels[0].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    True(first.Contains("ZIKV PRV MOI 0.1 3dpi"), string.Join(" | ", first));
    True(first.Contains("5BVdU 10µM+IFN-alpha 100U/mL 1dw"), string.Join(" | ", first));
    var second = p.Labels[1].Ops.OfType<TextOp>().Select(t => t.Text).ToList();
    True(second.Contains("Mock 72hpi"), string.Join(" | ", second));
    var qr = r.Labels[0].AllData;
    foreach (var expected in new[] { "Zika virus; strain PRV; MOI 0.1; 3 days post infection; infected 2026-11-27", "5BVdU 10 µM+IFN-alpha 100 U/mL; applied 2026-11-28; withdrawn 2026-11-30; 1 days withdrawal" })
        True(qr.Contains(expected), $"QR missing '{expected}':\n{qr}");

    combo.Values["applied"] = "28/11";
    True(!JobExpander.Expand(s, v, today, lib).Ok, "bad date rejected");
});

Test("QR edge and gap spacing; clipped text is flagged", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v["qr"] = true;
    s.Qr!.EdgeMm = 0.3; s.Qr.GapMm = 0.5; s.Qr.SizeMm = null; s.Qr.Placement = "inline";
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    var q = p.Labels[0].Ops.OfType<QrOp>().Single();
    Eq(0.3, q.X, "QR at its own edge space");
    // A code too big for the tape gets the whole dots per cell that fit, sized exactly: no wasted height.
    var lim = PrinterLimits.Default;
    True(q.SizeMm <= 19.05 - 0.6 + 1e-9, "within the tape height minus edge space");
    Eq(LabelLayoutEngine.QrDotsPerCell(q.Text, 19.05 - 0.6, lim), LabelLayoutEngine.QrDotsPerCell(q.Text, q.SizeMm, lim), "same dots per cell as the full height");
    Eq(Math.Round(q.X + q.SizeMm + 0.5, 3), Math.Round(p.Labels[0].Ops.OfType<TextOp>().Min(t => t.X), 3), "gap");
    True(SchemaValidator.Validate(new LabelSchema { Id = "x", Name = "x", Qr = new QrDef { EdgeMm = -1 } }, lib).Errors.Any(), "negative edge rejected");

    s.Label.MinFontMm = 2.5; s.Label.MaxLengthMm = 14; s.Label.LengthMode = "auto";
    p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    True(p.Labels[0].Ops.OfType<TextOp>().Any(t => t.IsClipped && t.FullWidthMm > t.WidthMm), "long text marked as clipped");

    // The same on the M211 (16 mm band, 203 dpi): the label keeps its max length, and the overflow is flagged.
    var m211 = new PrinterLimits(16.0, 203);
    var pm = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer, 12, m211);
    var lm = pm.Labels[0];
    True(lm.LengthMm - lm.QrPieceMm <= s.Label.MaxLengthMm + 1e-6, $"M211: text part within the max length ({lm.LengthMm - lm.QrPieceMm:0.0} mm)");
    True(lm.Ops.OfType<TextOp>().Any(t => t.IsClipped), "M211: overflow marked");
    True(pm.Warnings.Any(w => w.Contains("doesn't fit")), "M211: warned");
    var band = (19.05 - 16.0) / 2;
    True(lm.Ops.OfType<TextOp>().All(t => t.BaselineY - t.FontSizeMm >= band - 0.5 && t.BaselineY <= 19.05 - band + 0.01), "M211: text inside the printable band");
});


Test("QR text reads back into fields", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    var r = JobExpander.Expand(s, v, today, lib);
    var q = QrData.Parse(r.Labels[0].AllData)!;
    Eq("slide-organoid", q.TemplateId);
    True(q.Entries.Any(e => e.Key == "cell_line" && e.Value == "H9"), string.Join("; ", q.Entries));
    True(q.Entries.Any(e => e.Key == "organoid_age" && e.Value == "day 45"), "age");
    True(QrData.Parse("https://example.com") is null && QrData.Parse("") is null, "other codes are not ours");
    Eq("Date sectioned", QrData.Humanize("date_sectioned"));
});


Test("saved run: round trip keeps values, records, switches and overrides", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    v["date_collected"] = new DateTime(2026, 10, 30);
    v["slides"] = 6;
    v["qr"] = true;
    v.Disabled.Remove("treatment");
    v.HiddenLines.Remove("sectioned");
    var tr = v.SetRecords("treatment"); tr.Clear();
    var t = ConditionRecord.New(lib.Find("treatment")!, lib);
    var ag = t.Items("agents"); ag.Clear();
    var a1 = ConditionRecord.New(lib.Find("agent")!, lib); a1.Values["name"] = "5BVdU"; a1.Values["conc"] = "10";
    ag.Add(a1); tr.Add(t);
    var before = JobExpander.Expand(s, v, today, lib);
    True(before.Ok, string.Join("; ", before.Errors));

    var run = SavedRun.Capture("Ctx stain", s, v, lib, "{\"Length\":22}", before.Labels.Count);
    var back = SavedRun.FromJson(run.ToJson());
    Eq("Ctx stain", back.Name);
    Eq("slide-organoid", back.TemplateId);
    True(back.ConditionCopies.Any(c => c["id"]?.ToString() == "agent"), "nested conditions are copied");
    True(back.TemplateCopy?["id"]?.ToString() == "slide-organoid", "template copy");
    Eq(22, back.Overrides!["Length"]!.GetValue<int>());
    True(back.Summary.Contains("6 labels") && back.Summary.Contains("H9"), back.Summary);

    var restored = back.Restore(Load("slide-organoid"), lib, new DateTime(2027, 1, 1), out var notes);
    True(notes.Count == 0, string.Join("; ", notes));
    Eq(new DateTime(2026, 10, 30), restored["date_collected"], "date kept, not today");
    True(!restored.Disabled.Contains("treatment") && restored.Disabled.Contains("virus_infection"), "switches");
    True(!restored.HiddenLines.Contains("sectioned"), "lines");
    var after = JobExpander.Expand(Load("slide-organoid"), restored, today, lib);
    Eq(string.Join("\n", before.Labels.Select(l => l.AllData)), string.Join("\n", after.Labels.Select(l => l.AllData)), "same labels");

    True(Throws(() => SavedRun.FromJson("{\"id\":\"x\"}")), "other JSON rejected");
    True(back.FileName.EndsWith(".labelforge-run.json") && back.FileName.StartsWith("Ctx stain"), back.FileName);
});

Test("saved run: template changed since saving", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    var run = SavedRun.FromJson(SavedRun.Capture("old", s, v, lib).ToJson());
    var changed = Load("slide-organoid");
    changed.Fields.RemoveAll(f => f.Key == "date_sectioned");
    var restored = run.Restore(changed, lib, today, out var notes);
    True(notes.Any(n => n.Contains("date_sectioned")), string.Join("; ", notes));
    True(JobExpander.Expand(changed, restored, today, lib).Ok, "still prints");
});


Test("tape gauge: learning the roll length from prints", () =>
{
    var s = new RollStats();
    TapeGauge.Observe(s, 80);
    Eq<double?>(null, TapeGauge.LearnedLengthMm(s), "nothing learned yet");
    TapeGauge.AddPrinted(s, 150); TapeGauge.Observe(s, 78);   // 150 mm → 2 points
    Eq<double?>(null, TapeGauge.LearnedLengthMm(s), "2 points is too coarse");
    TapeGauge.AddPrinted(s, 80); TapeGauge.Observe(s, 77);    // 230 mm → 3 points
    Eq(230.0 * 100 / 3, TapeGauge.LearnedLengthMm(s)!.Value, "learned after 3 points");
    TapeGauge.Observe(s, 75);                                   // drop with nothing printed by us: ignored
    Eq(3, s.PercentDropped, "drops from other apps don't count");
    TapeGauge.Observe(s, 100);                                  // new roll
    Eq(100, s.LastPercent!.Value); Eq(0.0, s.MmSinceLastPercent);
    Eq(3, s.PercentDropped, "same part: what was learned is kept");
});

Test("tape gauge: estimates and print checks", () =>
{
    var s = new RollStats { EnteredLengthMm = 7620 };          // 7.62 m roll
    TapeGauge.Observe(s, 10);
    var e = TapeGauge.Estimate(10, s);
    Eq(762.0, e.RemainingMm!.Value); Eq(685.8, e.RemainingLowMm!.Value); Eq(TapeLengthSource.Entered, e.Source);
    Func<int, double> perLabel = n => 12 + 25.0 * n;            // 12 mm lead-in + 25 mm a label
    True(TapeGauge.Check(e, true, perLabel(20), 20, perLabel).Verdict == TapeVerdict.Ok, "fits");
    var tight = TapeGauge.Check(e, true, perLabel(28), 28, perLabel);
    Eq(TapeVerdict.MayRunOut, tight.Verdict, tight.Message);
    var over = TapeGauge.Check(e, true, perLabel(40), 40, perLabel);
    True(over.Blocks, over.Message);
    Eq(26, over.LabelsThatFit, "labels that fit in the pessimistic estimate");
    TapeGauge.AddPrinted(s, 500);
    Eq(262.0, TapeGauge.Estimate(10, s).RemainingMm!.Value, "printed since the last reading counts");
    True(TapeGauge.Check(TapeGauge.Estimate(0, s), true, 10, 1).Blocks, "empty blocks");
    True(TapeGauge.Check(e, false, 10, 1).Verdict == TapeVerdict.Invalid, "rejected tape blocks");
    Eq(TapeVerdict.Unknown, TapeGauge.Check(TapeGauge.Estimate(null, s), true, 10, 1).Verdict);
    var unknownRoll = TapeGauge.Estimate(4, new RollStats());
    True(unknownRoll.RemainingMm is null && TapeGauge.Check(unknownRoll, true, 100, 3).Verdict == TapeVerdict.Low, "low % with unknown roll warns");
    True(!TapeGauge.Check(TapeGauge.Estimate(50, new RollStats()), true, 100, 3).Blocks, "unknown roll never blocks above 0%");
});



Test("QR on by default; it goes on its own piece when the text won't fit beside it", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    True(v["qr"] is true, "QR on by default");
    var r = JobExpander.Expand(s, v, today, lib);
    var p = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var l = p.Labels[0];
    True(l.QrPieceMm > 0, "the all-details QR code doesn't leave room for the text: separate piece");
    var qr = l.Ops.OfType<QrOp>().Single();
    True(l.Ops.OfType<LineOp>().Any(o => Math.Abs(o.X1 - l.QrPieceMm) < 1e-6 && o.DashMm > 0), "dashed cut line at the end of the QR piece");
    Eq(Math.Round(qr.X + qr.SizeMm + (s.Qr!.EdgeMm ?? s.Label.MarginMm), 2), l.QrPieceMm, "piece = edge + QR + edge");
    var texts = l.Ops.OfType<TextOp>().ToList();
    True(texts.All(t => t.X >= l.QrPieceMm + s.Label.MarginMm - 1e-6), "text starts after the cut, with its own margin");
    True(texts.All(t => !t.IsClipped), "text fits once it has the whole label");
    True(l.LengthMm - l.QrPieceMm <= s.Label.MaxLengthMm + 1e-6, "the text part keeps the max length");
    True(p.Notes.Any(n => n.Contains("own piece")), "the preview explains it");
    Eq("L: SOX2-R|PAX6-G", texts.Select(t => t.Text).First(t => t.StartsWith("L:")), "colours as short codes");
    True(qr.Text.Contains("SOX2 1:500 Rabbit Red"), "the QR code keeps full colour names");
});

Test("QR beside the text when it fits; automatic size follows the content", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    s.Qr!.Content = "template"; s.Qr.Text = "S{n}";          // a tiny code: 21×21 cells
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer);
    var l = p.Labels[0];
    var qr = l.Ops.OfType<QrOp>().Single();
    Eq(0.0, l.QrPieceMm, "inline");
    Eq(Math.Round(21 * PrinterLimits.Default.TargetCellMm, 2), qr.SizeMm, "automatic size: 21 cells of 4 dots at 300 dpi");
    True(!l.Ops.OfType<LineOp>().Any(o => o.DashMm > 0 && o.X1 > 0 && o.X1 < l.LengthMm), "no cut line inside the label");
    s.Qr.Placement = "separate";
    var forced = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer).Labels[0];
    True(forced.QrPieceMm > 0, "separate when asked");
    True(SchemaValidator.Validate(new LabelSchema { Id = "x", Name = "x", Qr = new QrDef { Placement = "back" } }, lib).Errors.Any(), "bad placement rejected");
});

Test("QR content leaves out set-up values and omitted keys", () =>
{
    var s = Load("slide-organoid");
    var r = JobExpander.Expand(s, Organoid(s), today, lib);
    var all = r.Labels[0].AllData;
    foreach (var gone in new[] { "slides = ", "start = ", "rep = " })
        True(!all.Contains(gone), $"'{gone.Trim()}' left out:\n{all}");
    True(all.Contains("n = 001") && all.Contains("cell_line = H9"), all);
});


Test("automatic QR placement is one decision for the whole batch", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    s.Qr!.Content = "template"; s.Qr.Text = "S{n}";            // small code: fits beside short text
    v["slides"] = 2;
    var r = JobExpander.Expand(s, v, today, lib);
    var short1 = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    True(short1.Labels.All(l => l.QrPieceMm == 0), "all beside the text when all fit");
    // Make only the second slide's text long: the batch must switch together.
    var recs = r.Labels.ToList();
    var vars = new Dictionary<string, VarValue>(recs[1].Vars) { ["cell_line"] = new VarValue("A-very-long-cell-line-name-that-cannot-fit", null) };
    recs[1] = new LabelRecord { Index = recs[1].Index, Vars = vars, AxisValues = recs[1].AxisValues, Lists = recs[1].Lists, AllData = recs[1].AllData };
    var mixed = PrintPlanner.Build(s, recs, v, 19.05, measurer);
    True(mixed.Labels.All(l => l.QrPieceMm > 0), "one label needs its own piece, so every label gets one");
});


Test("QR placement edge cases: no text, and crowded text that more width can't help", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    s.Qr!.Content = "template"; s.Qr.Text = "S{n}"; s.Qr.Placement = "separate";
    foreach (var l in s.Lines.Where(l => l.Toggle)) v.HiddenLines.Add(FieldValues.LineId(s, s.Lines.IndexOf(l)));
    s.Lines.RemoveAll(l => !l.Toggle);
    var noText = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer).Labels[0];
    Eq(0.0, noText.QrPieceMm, "no text: no separate piece");

    var s2 = Load("slide-organoid");
    s2.Qr!.Content = "template"; s2.Qr.Text = "S{n}"; s2.Qr.Placement = "auto";
    for (var i = 0; i < 8; i++) s2.Lines.Add(new LineDef { Text = "x" });   // many short lines: small for lack of height
    var v2 = Organoid(s2);
    var crowded = PrintPlanner.Build(s2, JobExpander.Expand(s2, v2, today, lib).Labels, v2, 19.05, measurer).Labels[0];
    Eq(0.0, crowded.QrPieceMm, "more width wouldn't help, so the QR code stays beside the text");
});


Test("saved templates contain only real settings", () =>
{
    var s = Load("slide-organoid");
    var json = SchemaJson.Serialize(s);
    True(!json.Contains("effectivePlacement") && !json.Contains("EffectivePlacement"), "computed helper not written");
    var back = SchemaJson.Parse(json);
    Eq("auto", back.Qr!.Placement); True(back.Qr.Omit!.Contains("rep"), "omit kept"); Eq<double?>(null, back.Qr.SizeMm, "automatic size kept");
});


Test("numbers typed with a decimal comma are accepted", () =>
{
    True(JobExpander.IsNumber("0,1", "MOI "), "0,1");
    True(JobExpander.IsNumber("MOI 0.5", "MOI "), "prefix typed too");
    True(!JobExpander.IsNumber("abc", null), "text rejected");
});


Test("saved run with a damaged condition still opens", () =>
{
    var s = Load("slide-organoid");
    var run = SavedRun.Capture("x", s, Organoid(s), lib);
    run.Values["panel"] = new System.Text.Json.Nodes.JsonObject { ["records"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["values"] = "not an object" }) };
    var back = SavedRun.FromJson(run.ToJson());
    var restored = back.Restore(s, lib, today, out var notes);
    True(restored is not null, "restore didn't throw");
});


Test("M211: content stays in the 15.75 mm printable band; QR cells follow 203 dpi", () =>
{
    var m211 = new PrinterLimits(15.75, 203);
    var s = Load("slide-organoid");
    var v = Organoid(s);
    var p = PrintPlanner.Build(s, JobExpander.Expand(s, v, today, lib).Labels, v, 19.05, measurer, 12, m211);
    var l = p.Labels[0];
    var dead = (19.05 - 15.75) / 2;
    foreach (var t in l.Ops.OfType<TextOp>())
    {
        True(t.BaselineY - t.FontSizeMm * 0.8 >= dead - 1e-6, $"'{t.Text}' top inside the band");
        True(t.BaselineY + t.FontSizeMm * 0.25 <= 19.05 - dead + 1e-6, $"'{t.Text}' bottom inside the band");
    }
    var qr = l.Ops.OfType<QrOp>().Single();
    True(qr.Y >= dead - 1e-6 && qr.Y + qr.SizeMm <= 19.05 - dead + 1e-6, "QR inside the band");
    // The all-details code is too dense for 203 dpi on this band: the preview must say so.
    True(p.Warnings.Any(w => w.Contains("printer dot")), string.Join(" | ", p.Warnings));
    True(LabelLayoutEngine.QrDotsPerCell("S001", 8.0, m211) >= 3 && LabelLayoutEngine.QrDotsPerCell("S001", 7.5, m211) < 3, "21 cells need 7.9 mm for 3 dots at 203 dpi");
    Eq(Math.Round(4 * 25.4 / 203, 4), Math.Round(m211.TargetCellMm, 4), "automatic cells are 4 dots");
});

Test("Link QR: a short address that fits the M211 at 3+ dots per cell; page round-trips the details", () =>
{
    var m211 = new PrinterLimits(15.75, 203);
    var s = Load("slide-organoid");
    s.Qr!.Content = QrDef.Contents.Link;
    var v = Organoid(s);
    var labels = JobExpander.Expand(s, v, today, lib).Labels;
    var day = new DateTime(2026, 12, 14);
    var name = LabelPages.PageName(day, 7, LabelPages.NewId());
    True(System.Text.RegularExpressions.Regex.IsMatch(name, "^2026-12-14/007_[0-9a-z]{8}$"), name);
    Eq(LabelPages.PlaceholderName(day).Length, name.Length);
    Eq("l/2026-12-14/007_" + name[^8..] + ".md", LabelPages.PathFor(name));
    Eq(1, LabelPages.NextCount(Array.Empty<string>()));
    Eq(13, LabelPages.NextCount(new[] { "001_aaaaaaaa.md", "012_bbbbbbbb.md", "README.md", "003_cccccccc.md" }));

    foreach (var (repo, pg) in new[] { ("tshanebuckley/LabelForge-library", false), ("tshanebuckley/LabelForge-library", true), ("tshanebuckley/labels", true) })
    {
        for (var i = 0; i < labels.Count; i++) labels[i].Link = LabelPages.Url(repo, "main", pg, LabelPages.PageName(day, i + 1, LabelPages.NewId()));
        var pp = PrintPlanner.Build(s, labels, v, 19.05, measurer, 12, m211);
        var q = pp.Labels[0].Ops.OfType<QrOp>().Single();
        True(LabelLayoutEngine.QrDotsPerCell(q.Text, q.SizeMm, m211) >= 3, "scannable at 203 dpi: " + q.Text);
        Console.WriteLine($"    {repo} pages={pg}: {q.Text.Length} chars, QR {q.SizeMm:0.0} mm, {LabelLayoutEngine.QrDotsPerCell(q.Text, q.SizeMm, m211)} dots/cell, label {pp.Labels[0].LengthMm:0.0} mm, own piece {pp.Labels[0].Ops.OfType<LineOp>().Any()}");
    }

    // Both address styles are recognised; other repositories aren't.
    var gh = LabelPages.Url("Owner/Repo", "main", false, name);
    var pages = LabelPages.Url("Owner/Repo", "main", true, name);
    Eq($"https://owner.github.io/Repo/l/{name}", pages);
    Eq(name, LabelPages.PageNameFromUrl(gh, "owner/repo"));
    Eq(name, LabelPages.PageNameFromUrl(pages, "Owner/Repo"));
    Eq(name, LabelPages.PageNameFromUrl($"https://owner.github.io/l/{name}", "owner/owner.github.io"));
    True(LabelPages.PageNameFromUrl(gh, "someone/else") is null, "other repo");
    True(LabelPages.PageNameFromUrl("https://github.com/owner/repo/blob/main/l/abcdefgh.md", "owner/repo") is null, "no day folder");

    var md = LabelPages.Markdown(labels[0], "S001 | {{x}}", s.Name, new DateTime(2026, 12, 14, 9, 30, 0));
    var back = LabelPages.ParseMarkdown(md)!;
    var orig = QrData.Parse(labels[0].AllData)!;
    Eq(orig.TemplateId, back.TemplateId);
    Eq(orig.Entries.Count, back.Entries.Count);
    True(md.Contains("| Detail | Value |") && !md.Contains("{{"), "readable table, Liquid-safe");
});

Test("One job: strips of different lengths share a job, in order, unpadded", () =>
{
    var s = Load("slide-organoid");
    var v = Organoid(s);
    s.Label.CutBetween = "each";
    var labels = JobExpander.Expand(s, v, today, lib).Labels;
    var split = PrintPlanner.Build(s, labels, v, 19.05, measurer, 9, new PrinterLimits(16.0, 203));
    var one = PrintPlanner.Build(s, labels, v, 19.05, measurer, 9, new PrinterLimits(16.0, 203), oneJob: true);
    Eq(1, one.JobGroups().Count);
    Eq(one.Strips.Count, one.JobGroups()[0].Count);
    True(one.EstimatedTapeMm(9) <= split.EstimatedTapeMm(9) + 1e-6, $"one job uses no more tape ({one.EstimatedTapeMm(9):0.0} vs {split.EstimatedTapeMm(9):0.0} mm)");
});

Test("lablink fields: safe names, typed values, documented from the template, a kind the receiver accepts", () =>
{
    Eq("date_sectioned", LinkFields.SafeName("date sectioned"));
    Eq("_2nd", LinkFields.SafeName("2nd"));
    Eq("a.b-c", LinkFields.SafeName("a.b-c"));
    Eq(30L, LinkFields.Typed("30"));
    Eq(1.5, LinkFields.Typed("1.5"));
    Eq("001", LinkFields.Typed("001"));
    Eq(true, LinkFields.Typed("yes"));
    Eq("day 30", LinkFields.Typed("day 30"));
    True(LinkFields.Typed("") is null, "empty → null");
    Eq("labelforge.label", LinkFields.ChooseKind(new[] { "recap.metadata", "labelforge.label" }));
    Eq("recap.metadata", LinkFields.ChooseKind(new[] { "recap.images", "recap.metadata" }));
    Eq("x.y", LinkFields.ChooseKind(new[] { "x.y" }));

    var s = Load("slide-organoid");
    var v = Organoid(s);
    var rec = JobExpander.Expand(s, v, today, lib).Labels[0];
    var data = QrData.Parse(rec.AllData)!;
    var fields = LinkFields.From(data, s, lib);
    Eq("labelforge_template", fields[0].Name);
    Eq(data.Entries.Count + 1, fields.Count);
    True(fields.All(f => System.Text.RegularExpressions.Regex.IsMatch(f.Name, "^[A-Za-z_][A-Za-z0-9_.-]*$")), "lablink field names");
    True(fields.Select(f => f.Name).Distinct().Count() == fields.Count, "unique names");
    True(fields.All(f => f.Doc.Length > 0), "every field documented");
    var cell = fields.First(f => f.Name == "cell_line");
    True(cell.Doc.StartsWith("Cell line"), cell.Doc);
});

// Export display lists for visual inspection (rendered by tools/render_preview.py).
var outDir = Path.Combine(Directory.GetCurrentDirectory(), "preview-out");
Directory.CreateDirectory(outDir);
foreach (var (id, w, tweak) in new (string, double, Action<FieldValues>?)[]
{
    ("slide-standard", 19.05, null),
    ("tube-1-5ml", 12.7, null),
    ("tube-1-5ml", 12.7, v => v["qr"] = true),
    ("calibration", 19.05, null),
    ("slide-organoid", 19.05, v => { var o = Organoid(Load("slide-organoid")); foreach (var (k, x) in o.All) v[k] = x; v["qr"] = true; }),
})
{
    var s = Load(id);
    var v = FieldValues.FromDefaults(s, lib, today);
    tweak?.Invoke(v);
    var r = JobExpander.Expand(s, v, today, lib);
    var p = PrintPlanner.Build(s, r.Labels, v, w, measurer);
    var name = id + (tweak is null ? "" : "-qr");
    var dto = new
    {
        name, tapeWidthMm = w, labels = p.Labels.Count, printedMm = p.PrintedLengthMm,
        strips = p.Strips.Select(st => new
        {
            st.LengthMm,
            ops = st.Ops.Select(o => o switch
            {
                TextOp t => (object)new { kind = "text", t.Text, t.X, t.BaselineY, t.FontSizeMm, t.Bold, t.WidthMm },
                QrOp q => new { kind = "qr", q.Text, q.X, q.Y, q.SizeMm },
                LineOp l => new { kind = "line", l.X1, l.Y1, l.X2, l.Y2, l.WidthMm, l.DashMm },
                _ => new { kind = "?" },
            })
        })
    };
    File.WriteAllText(Path.Combine(outDir, name + ".json"), JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
}

Test("libraries: which repositories, the kept list, names", () =>
{
    True(LibraryRepos.IsLibrary("lab/stuff", null, new[] { "labelforge-library" }), "topic");
    True(LibraryRepos.IsLibrary("lab/stuff", "LabelForge library: label templates", null), "description");
    True(LibraryRepos.IsLibrary("lab/My-LabelForge-Lib", "", []), "name");
    True(!LibraryRepos.IsLibrary("lab/recap", "microscopy", new[] { "napari" }), "other repo");
    var gh = System.Text.Json.Nodes.JsonNode.Parse("""{"full_name":"lab/labelforge-library","private":true,"description":"x","default_branch":"trunk","topics":["labelforge-library"]}""");
    var r = LibraryRepos.FromGitHub(gh)!;
    Eq("trunk", r.DefaultBranch, "branch"); True(r.Private && r.Owner == "lab" && r.Name == "labelforge-library", "parts");
    True(LibraryRepos.IsLibrary(gh), "json");
    // a look at one account keeps other accounts' libraries and those entered by hand, and drops the account's gone ones
    var before = new List<LibraryRepo> { new("other/labelforge-x", false, "", "main"), new("lab/old-labelforge", false, "", "main") };
    var merged = LibraryRepos.Merge(new[] { r }, before, x => x.Owner != "lab");
    Eq("lab/labelforge-library,other/labelforge-x", string.Join(",", merged.Select(m => m.FullName)), "merge");
    var back = LibraryRepos.FromJson(LibraryRepos.ToJson(merged));
    Eq(2, back.Count, "json round trip"); Eq(r, back[0], "same record");
    Eq(0, LibraryRepos.FromJson("not json").Count, "bad cache");
    Eq("lab/lib", LibraryRepos.Normalize("https://github.com/lab/lib.git"), "address");
    Eq("lab/lib", LibraryRepos.Normalize(" lab/lib/ "), "plain");
    Eq(null, LibraryRepos.NameProblem("labelforge-library-2"), "ok name");
    True(LibraryRepos.NameProblem("my library") is not null && LibraryRepos.NameProblem("") is not null, "bad names");
    // the flag file: the one kind a repository holds
    Eq("templates", LibraryFlag.Parse("""{"labelforge":1,"holds":"templates"}"""), "flag holds");
    Eq("conditions", LibraryFlag.Parse("""{"labelforge":1,"holds":["Modules","junk"]}"""), "modules are conditions");
    Eq("", LibraryFlag.Parse("""{"labelforge":1,"holds":["templates","labels"]}"""), "several: to be chosen");
    Eq("", LibraryFlag.Parse("""{"labelforge":1}"""), "none: to be chosen");
    Eq(null, LibraryFlag.Parse("hello"), "not a flag"); Eq(null, LibraryFlag.Parse("""{"other":1}"""), "not ours");
    Eq("labels", LibraryFlag.Parse(LibraryFlag.Text("labels")), "flag round trip");
    var store = new LibraryRepo("lab/labels", false, "", "main", "labels");
    True(store.CanHold("labels") && !store.CanHold("templates") && store.IsMarked, "store holds labels only");
    True(!new LibraryRepo("lab/x", false, "", "main").CanHold("templates"), "unmarked holds nothing yet");
    Eq(store, LibraryRepos.FromJson(LibraryRepos.ToJson(new[] { store }))[0], "holds kept");
    // labels printed with another library are still recognised by it
    Eq("2026-12-01/001_abcdefgh", LabelPages.PageNameFromUrl("https://github.com/other/labelforge-x/blob/main/l/2026-12-01/001_abcdefgh.md", "other/labelforge-x"), "page of another library");
});

Test("settings a newer version adds are kept when saving", () =>
{
    var json = """{ "id": "t", "name": "T", "futureThing": { "a": 1 }, "label": { "tapeWidthMm": 12, "newGeometry": true }, "fields": [ { "key": "x", "type": "text", "shiny": "yes" } ], "lines": [ { "text": "{x}", "glow": 2 } ] }""";
    var again = SchemaJson.Serialize(SchemaJson.Parse(json));
    foreach (var k in new[] { "futureThing", "newGeometry", "shiny", "glow" }) True(again.Contains(k), "kept " + k);
    var c = ConditionStore.Parse("""{ "id": "c", "name": "C", "options": ["a"], "colourHint": "red", "fields": [] }""");
    True(ConditionStore.Serialize(c).Contains("colourHint"), "condition keeps unknown settings");
});

Test("a template built the way the Build view builds one is valid and prints", () =>
{
    // what Build's buttons add: a module, a field, a repeat, a running number, a line, a QR code
    var s = new LabelSchema { Id = "built", Name = "Built" };
    s.Conditions.Add(new LabelForge.Core.Conditions.ConditionRef { Ref = "cell_line" });
    s.Fields.Add(new FieldDef { Key = "field1", Label = "Field 1", Default = System.Text.Json.Nodes.JsonValue.Create("S1") });
    s.Repeat.Axes.Add(new AxisDef { Name = "r1", From = 1, To = 2 });
    s.Repeat.Counter = new CounterDef { Name = "n", Start = 1 };
    s.Lines.Add(new LineDef { Text = "{field1} {cell_line|short} R{r1} #{n:000}" });
    s.Qr = new QrDef { Content = QrDef.Contents.All };
    var json = SchemaJson.Serialize(s);
    var again = SchemaJson.Parse(json);
    var r = SchemaValidator.Validate(again, lib);
    True(r.IsValid, r.ToString());
    var vals = FieldValues.FromDefaults(again, lib, today);
    vals["cell_line"] = "HeLa"; // a module with no starting value is filled in on the Print screen
    var x = JobExpander.Expand(again, vals, today, lib);
    True(x.Ok, string.Join(";", x.Errors));
    True(x.Labels.Count >= 2, "labels: " + x.Labels.Count);
    Eq("S1", TemplateString.Render(again.Lines[0].Text, x.Labels[0].Vars).Split(' ')[0], "field printed");
    True(TemplateString.Render(again.Lines[0].Text, x.Labels[^1].Vars).Contains("R2"), "repeat printed");
});

Test("GitHub's token end dates are read", () =>
{
    Eq(new DateTimeOffset(2027, 12, 22, 5, 0, 0, TimeSpan.Zero), LibraryRepos.ParseTokenExpiry("2027-12-22 05:00:00 UTC"), "UTC");
    Eq(new DateTimeOffset(2027, 12, 22, 5, 0, 0, TimeSpan.FromHours(-5)), LibraryRepos.ParseTokenExpiry("2027-12-22 05:00:00 -0500"), "offset");
    Eq(null, LibraryRepos.ParseTokenExpiry(""), "none");
    Eq(null, LibraryRepos.ParseTokenExpiry("soon"), "not a date");
});

Test("a damaged library list is read as empty, not a crash", () =>
{
    Eq(0, LibraryRepos.FromJson("not json").Count, "not json");
    Eq(0, LibraryRepos.FromJson("{\"a\":1}").Count, "an object");
    Eq(1, LibraryRepos.FromJson("[\"text\", 3, {\"full_name\":\"o/n\",\"private\":\"yes\"}]").Count, "odd items skipped");
    Eq(null, LibraryRepos.FromGitHub(System.Text.Json.Nodes.JsonValue.Create("x")), "not an object");
});

// ---- labels for things another program sent (labtrack's QR codes)

LabDomain.Doc Job(string name) => LabDomain.Doc.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "labtrack", name + ".txt")));
List<string> Text(LabelSchema s, FieldValues v, LabelRecord r) =>
    PrintPlanner.Build(s, new List<LabelRecord> { r }, v, 19.05, measurer).Labels[0].Ops.OfType<TextOp>().Select(t => t.Text).ToList();

Test("labtrack slides: one label each, with its own values", () =>
{
    var s = Load("slide-tracked");
    var job = Job("slides");
    True(LabItems.IsFor(s, job) && !LabItems.IsFor(Load("tube-tracked"), job) && !LabItems.IsFor(Load("slide-organoid"), job), "which template it is for");
    Eq("4 items", LabItems.Count(job), "slides and a coverslip");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib, job);
    True(r.Ok, string.Join("; ", r.Errors));
    Eq("SL-0001 SL-0004 SL-0005 CV-0001", string.Join(" ", r.Labels.Select(l => TemplateString.Render("{code}", l.Vars))), "codes");
    var stained = Text(s, v, r.Labels[1]);
    True(stained[0].StartsWith("SL-0004 "), stained[0]);
    Eq("H9 Ctx d71", stained[1], "what it is of");
    Eq("L: ICP8-G|SOX2-R", stained[2], "left");
    Eq("M: ICP8-G|MAP2-FR", stained[3], "middle");
    True(stained.Contains("HSV1 KOS MOI 0.1 4dpi"), string.Join(" / ", stained));
    var unstained = Text(s, v, r.Labels[2]);
    True(unstained.All(t => !t.StartsWith("L:")), "a slide without stains has no section lines");
    var all = r.Labels[1].AllData;
    foreach (var part in new[] { "code = SL-0004", "Alexa Fluor 594", "infected 20", "Stained: 20", "Slides 11", "Section thickness: 20 µm", "Fixative: 4% PFA", "From: BL-0002", "Medium: Neural maintenance medium", "-80 °C" })
        True(all.Contains(part), $"\"{part}\" is missing from the QR code:\n{all}");
    Eq("SL-0004", QrData.Parse(all)!.Entries.First(e => e.Key == "code").Value, "read back");
    True(r.Labels[3].AllData.Contains("Cell type: Neural progenitor") || r.Labels[3].AllData.Contains("Cell type = "), "a coverslip's cell type");
});

Test("labtrack lineage: a pool of two wells stays two", () =>
{
    // This is what the old joined string could not say. PL-0001 is pooled from two wells of one
    // plate, and travelled as "P-0001 B1, P-0001 B2": a reader had to split on commas and then on
    // spaces, and a code containing either would have read as something else.
    var job = Job("tubes");
    var pool = job.Items.First(i => i.Code == "PL-0001");
    Eq("2", pool.MadeFrom!.Count.ToString(), "two sources");
    Eq("P-0001|P-0001", string.Join("|", pool.MadeFrom!.Select(f => f.Code)), "each code on its own");
    Eq("B1|B2", string.Join("|", pool.MadeFrom!.Select(f => f.Well)), "each well in its own field");

    // A single source with a well, and one with none, read the same way.
    var lysate = job.Items.First(i => i.Code == "RL-0005");
    Eq("P-0001 A5", lysate.MadeFrom![0].Named(), "a code and its well");
    True(job.Items.All(i => i.Details?.ContainsKey("From") != true), "the old text key is gone from what labtrack sends");

    // And the template still fills {from} from it.
    var s = Load("tube-tracked");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib, job);
    True(r.Ok, string.Join("; ", r.Errors));
    var pooled = r.Labels.First(l => TemplateString.Render("{code}", l.Vars) == "PL-0001");
    Eq("P-0001 B1, P-0001 B2", TemplateString.Render("{from}", pooled.Vars), "what a label prints for it");
});

Test("labtrack tubes: treatments, wells and boxes", () =>
{
    var s = Load("tube-tracked");
    var job = Job("tubes");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib, job);
    True(r.Ok, string.Join("; ", r.Errors));
    Eq(job.Items.Count, r.Labels.Count, "one label each");
    var tube = r.Labels.First(l => TemplateString.Render("{code}", l.Vars) == "RL-0005");
    var text = string.Join(" / ", Text(s, v, tube));
    foreach (var part in new[] { "RNA lysate", "KOLF2.1J", "HSV1 17syn+ MOI 0.1 2dpi", "Acyclovir 50µM", "P-0001 A5" }) True(text.Contains(part), $"{part}: {text}");
    var mock = r.Labels.First(l => TemplateString.Render("{code}", l.Vars) == "RL-0001");
    True(!string.Join(" ", Text(s, v, mock)).Contains("Acyclovir"), "one tube's treatment isn't another's");
    Eq(r.Labels.Count.ToString(), TemplateString.Render("{total}", tube.Vars), "total");
    v["copies"] = 2;
    Eq(2 * job.Items.Count, JobExpander.Expand(s, v, today, lib, job).Labels.Count, "copies of each");
    v["copies"] = 0;
    True(!JobExpander.Expand(s, v, today, lib, job).Ok, "the form's own fields are still checked");
});

Test("labtrack things on any other template", () =>
{
    // Filled in where it has a place; its own running number goes on; the form gives the rest.
    var s = Load("slide-organoid");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib, Job("slides"));
    True(r.Ok, string.Join("; ", r.Errors));
    Eq("#001 #002 #003 #004", string.Join(" ", r.Labels.Select(l => TemplateString.Render("#{n}", l.Vars))), "numbers");
    Eq("H9 d71", TemplateString.Render("{cell_line} {organoid_age}", r.Labels[0].Vars));
});

Test("an older antibody condition: the secondary goes with the other details", () =>
{
    var old = new ConditionStore(Path.Combine(AppContext.BaseDirectory, "conditions")).LoadLibrary();
    old.Find("antibody_stain")!.Fields.RemoveAll(f => f.Key == "secondary");
    var s = Load("slide-tracked");
    var r = JobExpander.Expand(s, FieldValues.FromDefaults(s, old, today), today, old, Job("slides"));
    True(r.Labels[1].AllData.Contains("L SOX2 secondary: Alexa Fluor 594"), r.Labels[1].AllData);
});

Test("a saved run keeps the things it was for", () =>
{
    var s = Load("tube-tracked");
    var run = SavedRun.Capture("x", s, FieldValues.FromDefaults(s, lib, today), lib);
    True(SavedRun.FromJson(run.ToJson()).LabJob is null, "none");
    run.LabJob = Job("tubes").ToJson();
    var back = LabDomain.Doc.FromJson(SavedRun.FromJson(run.ToJson()).LabJob!);
    Eq(Job("tubes").ToJson(), back.ToJson());
});

Test("a QR code that holds just the thing's code", () =>
{
    var s = Load("slide-tracked");
    True(s.Qr!.Content == QrDef.Contents.Code, "the tracked templates hold the code");
    var job = Job("slides");
    var v = FieldValues.FromDefaults(s, lib, today);
    var r = JobExpander.Expand(s, v, today, lib, job);
    var planned = PrintPlanner.Build(s, r.Labels, v, 19.05, measurer);
    var codes = planned.Labels.SelectMany(l => l.Ops.OfType<QrOp>()).Select(q => q.Text).ToList();
    Eq("SL-0001 SL-0004 SL-0005 CV-0001", string.Join(" ", codes), "each label's own code");
    // Every detail is still there for a label that holds them; a template without codes falls back to those.
    True(r.Labels[0].AllData.Contains("Fixative"), "the details are kept");
    s.Qr.Content = QrDef.Contents.Code;
    var plain = Load("calibration");
    plain.Qr = new QrDef { Content = QrDef.Contents.Code };
    var pv = FieldValues.FromDefaults(plain, lib, today);
    var pr = JobExpander.Expand(plain, pv, today, lib);
    True(pr.Labels[0].Code is null, "nothing here has a code");
    Eq(0, SchemaValidator.Validate(s, lib).Errors.Count, string.Join("; ", SchemaValidator.Validate(s, lib).Errors));
});

// ---- passing labtrack's own record on to a desktop program
// The slide's QR code holds its code and what someone needs at the microscope. labtrack's record travels
// another way: LabelForge kept it when the labels were made, and sends it when a desktop takes one.

Test("one thing out of a labtrack job, as a document of its own", () =>
{
    var job = Job("slides");
    True(job.Items.Count > 1, $"the job has several things ({job.Items.Count})");
    var code = job.Items[1].Code;
    var one = LabItems.One(job, code);
    True(one is not null, "the thing is found by its code");
    True(one!.Items.Count == 1, $"one thing only, not {one.Items.Count}");
    True(one.Items[0].Code == code, $"and it is {code}");
    True(one.Kind == job.Kind && one.From == job.From, "the document keeps what it was");
    // Round trip through the compact code, which is how it travels: a field value is a scalar.
    var read = LabDomain.Doc.Read(one.Code());
    True(read.Items.Count == 1 && read.Items[0].Code == code, "it survives its compact code");
    True(LabDomain.Doc.IsCode(one.Code()), "and labdomain knows that code for one of its own");
    True(LabItems.One(job, "NOPE-9999") is null, "a code that is not there finds nothing");
    True(LabItems.One(job, "") is null, "and nor does no code");
});

Test("the thing is found across the runs that were saved", () =>
{
    var slides = Job("slides");
    var tubes = Job("tubes");
    var jobs = new[] { null, "not json at all", tubes.ToJson(), slides.ToJson() };
    var want = slides.Items[0].Code;
    var found = LabItems.Find(jobs, want);
    True(found is not null && found.Items[0].Code == want, $"{want} is found past a run that cannot be read");
    var fromTubes = tubes.Items[0].Code;
    True(LabItems.Find(jobs, fromTubes)?.Items[0].Code == fromTubes, "and so is one in the other job");
    True(LabItems.Find(jobs, "NOPE-9999") is null, "a code in none of them finds nothing");
    True(LabItems.Find(new string?[] { null }, want) is null, "and no jobs find nothing");
});

Test("a document is sent only to a desktop that takes one", () =>
{
    True(LinkFields.DocumentKindOf(new[] { "labdomain.document", "iris.metadata" }) == "labdomain.document",
        "the labdomain kind is recognised");
    True(LinkFields.DocumentKindOf(new[] { "iris.metadata" }) is null,
        "a desktop that takes no document says so by not listing one");
    True(LinkFields.DocumentKindOf(new[] { "LABDOMAIN.DOCUMENT" }) == "LABDOMAIN.DOCUMENT", "whatever its letters");
    True(LinkFields.DocumentKindOf(new[] { "labdomain.something-else" }) is null, "and only the name labdomain gives");
    // The name is labdomain's, not LabelForge's: both ends agree by using labdomain, not with each other.
    True(LinkFields.DocumentKindOf(new[] { LabDomain.Doc.LinkKind }) == LabDomain.Doc.LinkKind, "labdomain's own name");
    True(LinkFields.DocumentField == LabDomain.Doc.LinkField, "and the field is labdomain's name too");
    True(LinkFields.DocumentKindOf(Array.Empty<string>()) is null, "and none at all is none");
    // The old choice is untouched, so a desktop that was never updated gets what it always got.
    True(LinkFields.ChooseKind(new[] { "iris.metadata" }) == "iris.metadata", "flat fields still chosen");
    True(LinkFields.ChooseKind(new[] { "labelforge.label", "iris.metadata" }) == "labelforge.label", "and ours first");
});


Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// <summary>Roboto-like average advance widths: regular ~0.53 em, condensed ~0.44 em, bold +6%.</summary>
sealed class ApproxMeasurer : ITextMeasurer
{
    public double MeasureWidthMm(string text, double fontSizeMm, bool bold, string font)
    {
        double em = 0;
        foreach (var c in text)
            em += c switch
            {
                ' ' => 0.25, 'i' or 'l' or 'I' or '.' or ',' or '|' or '!' => 0.25, 'm' or 'w' or 'M' or 'W' => 0.85,
                >= '0' and <= '9' => 0.56, >= 'A' and <= 'Z' => 0.62, _ => 0.52,
            };
        if (font == "mono") em = text.Length * 0.6;
        var width = font switch { "condensed" => 0.84, "serif" => 0.95, _ => 1.0 };
        return em * fontSizeMm * width * (bold ? 1.06 : 1.0);
    }
}
