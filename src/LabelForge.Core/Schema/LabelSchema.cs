using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LabDomain;

namespace LabelForge.Core.Schema;

/// <summary>
/// A reusable print template. Stored as JSON; the app builds its input form from
/// <see cref="Fields"/>, expands one label per combination of <see cref="Repeat"/> axes,
/// and lays out each label from <see cref="Lines"/> (plus an optional QR code).
/// </summary>
public sealed class LabelSchema
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>
    /// What this template is for, when another program sends things to print labels for: "slide", "coverslip", "tube",
    /// "block". Scanning a job opens a template that lists its kind; any other can still be chosen.
    /// </summary>
    public List<string>? Items { get; set; }

    public LabelGeometry Label { get; set; } = new();

    /// <summary>
    /// Conditions from the condition library that this template uses. Set conditions become repeat axes
    /// (in this order, outermost first, before <see cref="RepeatDef.Axes"/>); single conditions are one value
    /// per batch. Each is available as a placeholder named by its key, e.g. {treatment} or {treatment|short}.
    /// </summary>
    public List<LabelForge.Core.Conditions.ConditionRef> Conditions { get; set; } = new();

    public List<FieldDef> Fields { get; set; } = new();
    public RepeatDef Repeat { get; set; } = new();
    public List<LineDef> Lines { get; set; } = new();
    public QrDef? Qr { get; set; }
}

/// <summary>Physical layout and tape-saving rules. All lengths in millimetres.</summary>
public sealed class LabelGeometry
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    /// <summary>Tape width used when no printer is connected (0.75 in = 19.05 mm).</summary>
    public double TapeWidthMm { get; set; } = 19.05;

    /// <summary>When true, the width reported by the connected printer overrides <see cref="TapeWidthMm"/>.</summary>
    public bool UsePrinterTapeWidth { get; set; } = true;

    /// <summary>"auto" = shortest length that fits the text (clamped to min/max); "fixed" = always <see cref="FixedLengthMm"/>.</summary>
    public string LengthMode { get; set; } = "auto";
    public double FixedLengthMm { get; set; } = 25;
    public double MinLengthMm { get; set; } = 6;
    public double MaxLengthMm { get; set; } = 60;

    /// <summary>Blank border kept on every side of a label's content.</summary>
    public double MarginMm { get; set; } = 0.8;

    /// <summary>Line height as a multiple of font size.</summary>
    public double LineSpacing { get; set; } = 1.1;

    /// <summary>Give every label in a batch the length of the longest one (neater, uses more tape).</summary>
    public bool UniformLength { get; set; } = false;

    /// <summary>Older templates: true = condensed typeface. Superseded by <see cref="Font"/>.</summary>
    public bool Condensed { get; set; } = true;

    /// <summary>Typeface: "condensed" (narrow, ~20% shorter labels), "sans", "mono" or "serif". Default from <see cref="Condensed"/>.</summary>
    public string? Font { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveFont => Font ?? (Condensed ? LabelFontNames.Condensed : LabelFontNames.Sans);

    /// <summary>
    /// Largest em size for text. Tape width is already paid for, but length isn't: smaller text means
    /// shorter labels. Lines keep their relative sizes and the block is centred across the tape.
    /// </summary>
    public double MaxFontMm { get; set; } = 3.0;

    /// <summary>Text is never shrunk below this size; a warning is raised instead.</summary>
    public double MinFontMm { get; set; } = 1.3;

    /// <summary>
    /// Scissor guides at the start of every label (the first one too, which also marks where to trim the printer's
    /// blank lead): "line" (dashed line across with ticks at the edges, like the QR code's cut line), "ticks",
    /// "dashed" or "none".
    /// </summary>
    public string CutGuides { get; set; } = "line";

    /// <summary>
    /// Where the printer's cutter cuts: "none" (one strip per job, cut with scissors at the guides),
    /// "each" (auto-cut every label) or the name of a repeat axis (cut whenever that value changes,
    /// for example one strip per condition).
    /// </summary>
    public string CutBetween { get; set; } = "none";

    /// <summary>Longest single strip sent to the printer; longer runs are split.</summary>
    public double MaxStripMm { get; set; } = 400;
}

/// <summary>Typeface choices for label text. The app maps each to the closest installed font on the device.</summary>
public static class LabelFontNames
{
    public const string Condensed = "condensed", Sans = "sans", Mono = "mono", Serif = "serif";
    public static readonly (string Id, string Name)[] All =
    {
        (Condensed, "Condensed (narrowest)"), (Sans, "Sans-serif"), (Mono, "Monospace"), (Serif, "Serif"),
    };
}

public static class FieldTypes
{
    public const string Text = "text";
    public const string Integer = "integer";
    public const string Choice = "choice";
    public const string List = "list";
    public const string Date = "date";
    public const string Bool = "bool";

    public static readonly string[] All = { Text, Integer, Choice, List, Date, Bool };
}

/// <summary>One input in the generated form.</summary>
public sealed class FieldDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Key { get; set; } = "";
    public string Type { get; set; } = FieldTypes.Text;
    public string? Label { get; set; }
    public string? Help { get; set; }

    /// <summary>Default value. For dates, "today" is allowed. For lists, a JSON array of strings.</summary>
    public JsonNode? Default { get; set; }

    public bool Required { get; set; }
    public int? Min { get; set; }
    public int? Max { get; set; }
    public int? MaxLength { get; set; }
    public List<string>? Options { get; set; }

    /// <summary>Default display format for dates (e.g. "yyyy-MM-dd") or integers (e.g. "000").</summary>
    public string? Format { get; set; }

    [JsonIgnore] public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Key : Label!;
}

/// <summary>
/// Cartesian product of axes, outermost first. Example: axes [cond, rep] with
/// cond = [Ctrl, DrugA] and rep = 1..3 gives Ctrl-1, Ctrl-2, Ctrl-3, DrugA-1, ...
/// </summary>
public sealed class RepeatDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public List<AxisDef> Axes { get; set; } = new();
    public CounterDef? Counter { get; set; }

    /// <summary>Identical copies of each label (number or field reference).</summary>
    public JsonNode? CopiesEach { get; set; }
}

/// <summary>
/// One repeat dimension. Exactly one source: <see cref="Field"/> (a list field),
/// <see cref="Values"/> (inline list) or <see cref="From"/>/<see cref="To"/> (integer range;
/// each may be a number or a field reference such as "replicates").
/// </summary>
public sealed class AxisDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Name { get; set; } = "";
    public string? Field { get; set; }
    public List<string>? Values { get; set; }
    public JsonNode? From { get; set; }
    public JsonNode? To { get; set; }
    public int Step { get; set; } = 1;
}

/// <summary>A running number that increases by <see cref="Step"/> on every label.</summary>
public sealed class CounterDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Name { get; set; } = "n";
    public JsonNode? Start { get; set; }
    public int Step { get; set; } = 1;
}

/// <summary>A text line. <see cref="Text"/> uses placeholders like "{cond} R{rep:00}".</summary>
public sealed class LineDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Text { get; set; } = "";

    /// <summary>Relative height; the available tape width is shared out by these weights.</summary>
    public double Size { get; set; } = 1;
    public bool Bold { get; set; }

    /// <summary>"left", "center" or "right".</summary>
    public string Align { get; set; } = "left";

    /// <summary>Name of a bool field; the line is omitted when that field is false.</summary>
    public string? ShowIf { get; set; }

    /// <summary>
    /// Repeat this line once per item of a multi-field condition's list, e.g. "panel.sections" gives one line per
    /// section. Inside, placeholders name the item's fields ({position|short}, {stains}) plus {i} (1, 2, 3…).
    /// </summary>
    public string? ForEach { get; set; }

    /// <summary>Stable id for this line (used to remember whether it is shown). Defaults to "line1", "line2"…</summary>
    public string? Id { get; set; }

    /// <summary>Name shown next to this line's on/off switch in the form, e.g. "Sections &amp; stains".</summary>
    public string? Label { get; set; }

    /// <summary>Let the user switch this line off in the form (its data still goes into an "all data" QR code).</summary>
    public bool Toggle { get; set; }

    /// <summary>For toggleable lines: shown when a new batch starts?</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Typeface for this line only (one of <see cref="LabelFontNames"/>); default: the label's font.</summary>
    public string? Font { get; set; }

    /// <summary>Make this line bigger or smaller (1 = normal, 1.2 = 20% bigger). If lines no longer fit the tape, all shrink together.</summary>
    public double Scale { get; set; } = 1;
}

public sealed class QrDef
{
    /// <summary>Settings this version doesn't know (e.g. from a newer LabelForge): kept as they are on save.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    /// <summary>"template" (default): encode <see cref="Text"/>. "all": encode every value of the label, including
    /// lines that are switched off and full multi-field details (each condition's detail format). "link": the address
    /// of a web page with all the details (saved to a GitHub repository when printing): a short code that any phone
    /// camera opens in the browser. "code": the thing's own code (SL-A0004), which LabelForge looks up in a data
    /// repository when it is scanned, so that the label always shows what is recorded now.</summary>
    public string Content { get; set; } = "template";

    public static class Contents
    {
        public const string Template = "template", All = "all", Link = "link", Code = "code";
    }
    public string Text { get; set; } = "";
    public string? ShowIf { get; set; }

    /// <summary>
    /// Side of the square in mm. Empty = automatic: just big enough for cells of <see cref="CellMm"/>, up to the
    /// tape height. Less text in the code → a smaller code → more room for the label's text.
    /// </summary>
    public double? SizeMm { get; set; }

    /// <summary>Cell size the automatic size aims for (default 0.34 mm = 4 dots at 300 dpi; phones read these reliably).</summary>
    public double? CellMm { get; set; }

    /// <summary>
    /// Where the QR code goes: "inline" (beside the text, default), "separate" (on its own piece at the start of the
    /// label, behind a printed cut line, to cut off and stick on the other side of the slide; the text then gets the
    /// whole label length) or "auto" (inline when the text fits at its smallest size, otherwise separate).
    /// </summary>
    public string? Placement { get; set; }

    /// <summary>Keys to leave out of the "all" content (e.g. a replicate counter that says nothing about the sample).</summary>
    public List<string>? Omit { get; set; }

    public static class Placements
    {
        public const string Inline = "inline", Separate = "separate", Auto = "auto";
        public static readonly string[] All = { Inline, Separate, Auto };
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectivePlacement => Placement is { Length: > 0 } p ? p : Placements.Inline;
    public const double DefaultCellMm = 0.34;

    /// <summary>Space between the label edges and the QR code (default: the label margin). Smaller = bigger QR possible.</summary>
    public double? EdgeMm { get; set; }

    /// <summary>Space between the QR code and the text (default: the label margin).</summary>
    public double? GapMm { get; set; }
}
