using LabelForge.Core.Schema;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>QR placement and size controls, shared by the Print screen (overrides) and the template editor.</summary>
public static class QrControls
{
    private static readonly (string Value, string Label)[] Placements =
    {
        (QrDef.Placements.Auto, "Beside the text; on its own piece if the text won't fit"),
        (QrDef.Placements.Inline, "Always beside the text"),
        (QrDef.Placements.Separate, "Always on its own piece, to cut off"),
    };

    public static View Placement(QrDef qr, Action<string> changed)
    {
        var picker = new Picker { Title = "Where the QR code goes", ItemsSource = Placements.Select(p => p.Label).ToList() };
        picker.SelectedIndex = Math.Max(0, Array.FindIndex(Placements, p => p.Value == qr.EffectivePlacement));
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            qr.Placement = Placements[picker.SelectedIndex].Value;
            changed(qr.Placement);
        };
        return Theme.Field("Where the QR code goes", picker,
            "On its own piece, the QR code is printed first with a dashed cut line after it: cut there and stick it on the other side of the slide. The text then gets the whole label length.", out _);
    }

    /// <summary>What the code holds: the template's own text (if it has one), all the details, a link to a page with them, or the thing's own code.</summary>
    public static View Content(QrDef qr, Action<string> changed)
    {
        var options = new List<(string Value, string Label)>();
        if (qr.Text.Length > 0 || qr.Content == QrDef.Contents.Template) options.Add((QrDef.Contents.Template, "The template's QR text"));
        options.Add((QrDef.Contents.All, "All the details"));
        options.Add((QrDef.Contents.Link, "A link to a web page with all the details"));
        options.Add((QrDef.Contents.Code, "Just its code (looked up in labtrack's repository)"));
        var picker = new Picker { Title = "What the QR code holds", ItemsSource = options.Select(o => o.Label).ToList() };
        picker.SelectedIndex = Math.Max(0, options.FindIndex(o => o.Value == qr.Content));
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            qr.Content = options[picker.SelectedIndex].Value;
            changed(qr.Content);
        };
        return Theme.Field("What the QR code holds", picker,
            "The smallest code is the thing's own code (SL-A0004): scanning it in LabelForge looks it up in the data repository labtrack pushes to, "
            + "so a reprinted label always shows what is recorded now. A link is next smallest, and any phone camera opens it in the browser: each "
            + "label's details are saved as a page in the label store on GitHub when printing. Both need GitHub (Templates → Shared library).", out _);
    }

    /// <summary>"Automatic size" switch, with a size stepper shown when it's off.</summary>
    public static View Size(QrDef qr, LabelGeometry g, Action<double?> changed)
    {
        var maxQr = Math.Max(5, Math.Floor((g.TapeWidthMm - 2 * (qr.EdgeMm ?? g.MarginMm)) * 2) / 2);
        var auto = new CheckBox { IsChecked = qr.SizeMm is null, VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetDescription(auto, "Automatic QR code size");
        var autoRow = new HorizontalStackLayout
        {
            Spacing = 4,
            Children = { auto, new Label { Text = "Automatic size: the smallest code that phones read reliably", VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface) },
        };
        var holder = new VerticalStackLayout();
        void BuildStepper()
        {
            holder.Children.Clear();
            if (auto.IsChecked) return;
            holder.Add(Theme.LengthStepper("QR code size", $"Up to {maxQr:0.#} mm on this tape. Bigger scans more reliably but leaves less room for text.",
                () => Math.Min(qr.SizeMm ?? maxQr, maxQr), v => { qr.SizeMm = v; changed(v); }, 0.5, 5, maxQr));
        }
        auto.CheckedChanged += (_, e) =>
        {
            qr.SizeMm = e.Value ? null : maxQr;
            changed(qr.SizeMm);
            BuildStepper();
        };
        BuildStepper();
        return new VerticalStackLayout { Spacing = 6, Children = { autoRow, holder } };
    }
}
