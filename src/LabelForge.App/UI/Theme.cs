using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// Visual system, following Material Design 3 and WCAG 2.2 AA:
///  • every interactive control is at least 48×48 (Material touch target; WCAG 2.5.8 asks for ≥ 24),
///  • text colours meet 4.5:1 contrast on their surfaces, in light and dark themes,
///  • every input has a visible label, and errors appear as text next to the control (WCAG 3.3.1/3.3.2),
///  • icon-only buttons carry a screen-reader description and a tooltip.
/// </summary>
public static class Theme
{
    public const string IconFont = "MaterialIcons";
    public const double Touch = 48;
    public const double Gap = 8;

    /// <summary>Right/bottom space so overlay scrollbars (Windows) never cover controls.</summary>
    public const double ScrollGutter = 18;

    // ---- colour roles (light, dark) ----
    public static readonly (Color L, Color D) Primary = (Color.FromArgb("#1F4E79"), Color.FromArgb("#A2C9FF"));
    public static readonly (Color L, Color D) OnPrimary = (Colors.White, Color.FromArgb("#00315B"));
    public static readonly (Color L, Color D) PrimaryContainer = (Color.FromArgb("#D3E4FF"), Color.FromArgb("#00487F"));
    public static readonly (Color L, Color D) OnPrimaryContainer = (Color.FromArgb("#001C38"), Color.FromArgb("#D3E4FF"));
    public static readonly (Color L, Color D) Background = (Color.FromArgb("#F3F5F9"), Color.FromArgb("#111318"));
    public static readonly (Color L, Color D) Surface = (Colors.White, Color.FromArgb("#1D2024"));
    public static readonly (Color L, Color D) SurfaceVariant = (Color.FromArgb("#E7E9F0"), Color.FromArgb("#2B2F35"));
    public static readonly (Color L, Color D) OnSurface = (Color.FromArgb("#191C20"), Color.FromArgb("#E2E2E9"));
    public static readonly (Color L, Color D) OnSurfaceVariant = (Color.FromArgb("#44474E"), Color.FromArgb("#C4C6D0"));
    public static readonly (Color L, Color D) Outline = (Color.FromArgb("#74777F"), Color.FromArgb("#8E9099"));
    public static readonly (Color L, Color D) OutlineVariant = (Color.FromArgb("#C4C6D0"), Color.FromArgb("#44474E"));
    public static readonly (Color L, Color D) Error = (Color.FromArgb("#BA1A1A"), Color.FromArgb("#FFB4AB"));
    /// <summary>Amber for "running low" (≥ 4.5:1 on the light and dark surfaces).</summary>
    public static readonly (Color L, Color D) Warning = (Color.FromArgb("#8A5100"), Color.FromArgb("#FFB870"));
    public static readonly (Color L, Color D) ErrorContainer = (Color.FromArgb("#FFDAD6"), Color.FromArgb("#93000A"));
    public static readonly (Color L, Color D) OnErrorContainer = (Color.FromArgb("#410002"), Color.FromArgb("#FFDAD6"));
    public static readonly (Color L, Color D) WarningContainer = (Color.FromArgb("#FFEFC7"), Color.FromArgb("#5B4300"));
    public static readonly (Color L, Color D) OnWarningContainer = (Color.FromArgb("#3D2E00"), Color.FromArgb("#FFDF9E"));
    public static readonly (Color L, Color D) Success = (Color.FromArgb("#1B6C3A"), Color.FromArgb("#8BD8A0"));

    // ---- icon glyphs (Material Icons code points) ----
    public static class Icons
    {
        public const string Add = "", Delete = "", Print = "", Refresh = "", Save = "";
        public const string Close = "", Edit = "", Copy = "", Share = "", Upload = "";
        public const string Scan = "\uf206", Flash = "\ue3e7";
        public const string FolderOpen = "\ue2c8", Cloud = "\ue2bd", CloudUpload = "\ue2c3", CloudDownload = "\ue2c0", CloudOff = "\ue2c1";
        public const string History = "\ue889", Login = "\uea77", Logout = "\ue9ba", Download = "\uf090", Public = "\ue80b", OpenInNew = "\ue89e";
        public const string More = "\ue5d4", NewTemplate = "\ue02e", Json = "\uead3", Settings = "\ue8b8";
        public const string Restore = "", Bluetooth = "", LinkOff = "", Warning = "";
        public const string Link = "\ue157", Send = "\ue163", Code = "\ue86f";
        public const string Error = "", Check = "", Tune = "", Search = "";
        public const string Up = "", Down = "", Info = "", Paste = "", Label = "";
        public const string Science = "", List = "", Ruler = "";
    }

    // ---- helpers ----
    public static T Bg<T>(this T v, (Color L, Color D) c) where T : VisualElement
    { v.SetAppThemeColor(VisualElement.BackgroundColorProperty, c.L, c.D); return v; }

    public static Label Fg(this Label v, (Color L, Color D) c)
    { v.SetAppThemeColor(Label.TextColorProperty, c.L, c.D); return v; }

    public static void ApplyGlobalStyles(ResourceDictionary resources)
    {
        // Theme-independent sizing for built-in controls; colours are set per control by the factories below.
        foreach (var t in new[] { typeof(Entry), typeof(Picker), typeof(DatePicker) })
        {
            var s = new Style(t);
            s.Setters.Add(new Setter { Property = VisualElement.MinimumHeightRequestProperty, Value = Touch });
            s.Setters.Add(new Setter { Property = t == typeof(Entry) ? Entry.FontSizeProperty : t == typeof(Picker) ? Picker.FontSizeProperty : DatePicker.FontSizeProperty, Value = 16.0 });
            resources.Add(s);
        }
        var b = new Style(typeof(Button));
        b.Setters.Add(new Setter { Property = VisualElement.MinimumHeightRequestProperty, Value = Touch });
        b.Setters.Add(new Setter { Property = VisualElement.MinimumWidthRequestProperty, Value = Touch });
        b.Setters.Add(new Setter { Property = Button.FontSizeProperty, Value = 15.0 });
        resources.Add(b);
        var page = new Style(typeof(ContentPage)) { ApplyToDerivedTypes = true };
        resources.Add(page);
    }

    // ---- text ----
    public static Label Title(string text) =>
        new Label { Text = text, FontSize = 22, FontAttributes = FontAttributes.Bold }.Fg(OnSurface);

    public static Label SectionTitle(string text) =>
        new Label { Text = text, FontSize = 17, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 0, 0, 2), LineBreakMode = LineBreakMode.WordWrap }.Fg(OnSurface);

    public static Label Body(string text, double size = 15) =>
        new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }.Fg(OnSurface);

    public static Label Secondary(string text, double size = 13) =>
        new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }.Fg(OnSurfaceVariant);

    public static Label FieldLabel(string text, bool required = false) =>
        new Label
        {
            FontSize = 14, FontAttributes = FontAttributes.Bold,
            FormattedText = required
                ? new FormattedString { Spans = { new Span { Text = text }, new Span { Text = "  required", FontAttributes = FontAttributes.None, FontSize = 12 } } }
                : null,
            Text = required ? null : text,
        }.Fg(OnSurface);

    public static Label ErrorText() =>
        new Label { FontSize = 13, IsVisible = false, LineBreakMode = LineBreakMode.WordWrap }.Fg(Error);

    public static void ShowError(Label errorLabel, string? message)
    {
        errorLabel.Text = message is null ? "" : "⚠ " + message;
        errorLabel.IsVisible = message is not null;
    }

    // ---- containers ----
    public static Border Card(View content, double padding = 16) =>
        new Border
        {
            Content = content,
            Padding = padding,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
        }.Bg(Surface).WithStroke(OutlineVariant);

    public static Border WithStroke(this Border b, (Color L, Color D) c)
    { b.SetAppThemeColor(Border.StrokeProperty, c.L, c.D); return b; }

    /// <summary>A coloured message box for errors or warnings (status, not just colour: it has an icon and text).</summary>
    public static Border Notice(bool error, out VerticalStackLayout lines)
    {
        lines = new VerticalStackLayout { Spacing = 4 };
        var icon = new Label { Text = error ? Icons.Error : Icons.Warning, FontFamily = IconFont, FontSize = 20, VerticalOptions = LayoutOptions.Start }
            .Fg(error ? OnErrorContainer : OnWarningContainer);
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        grid.Add(icon, 0, 0);
        grid.Add(lines, 1, 0);
        return new Border
        {
            Content = grid, Padding = 12, StrokeThickness = 0, IsVisible = false,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
        }.Bg(error ? ErrorContainer : WarningContainer);
    }

    // ---- buttons ----
    private static FontImageSource Glyph(string glyph, (Color L, Color D) color, double size = 18)
    {
        var src = new FontImageSource { Glyph = glyph, FontFamily = IconFont, Size = size };
        src.SetAppThemeColor(FontImageSource.ColorProperty, color.L, color.D);
        return src;
    }

    /// <summary>Filled button: the one main action on a screen.</summary>
    public static Button FilledButton(string text, string? icon = null)
    {
        var b = new Button { Text = text, CornerRadius = 24, Padding = new Thickness(20, 0), FontAttributes = FontAttributes.Bold };
        b.SetAppThemeColor(Button.BackgroundColorProperty, Primary.L, Primary.D);
        b.SetAppThemeColor(Button.TextColorProperty, OnPrimary.L, OnPrimary.D);
        if (icon is not null) { b.ImageSource = Glyph(icon, OnPrimary); b.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8); }
        return b;
    }

    /// <summary>Tonal button: important but secondary actions.</summary>
    public static Button Tonal(string text, string? icon = null)
    {
        var b = new Button { Text = text, CornerRadius = 24, Padding = new Thickness(18, 0) };
        b.SetAppThemeColor(Button.BackgroundColorProperty, PrimaryContainer.L, PrimaryContainer.D);
        b.SetAppThemeColor(Button.TextColorProperty, OnPrimaryContainer.L, OnPrimaryContainer.D);
        if (icon is not null) { b.ImageSource = Glyph(icon, OnPrimaryContainer); b.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8); }
        return b;
    }

    /// <summary>Outlined button: neutral actions.</summary>
    public static Button Outlined(string text, string? icon = null)
    {
        var b = new Button { Text = text, CornerRadius = 24, Padding = new Thickness(16, 0), BorderWidth = 1, BackgroundColor = Colors.Transparent };
        b.SetAppThemeColor(Button.BorderColorProperty, Outline.L, Outline.D);
        b.SetAppThemeColor(Button.TextColorProperty, Primary.L, Primary.D);
        if (icon is not null) { b.ImageSource = Glyph(icon, Primary); b.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6); }
        return b;
    }

    /// <summary>Text-only button: low-emphasis actions.</summary>
    public static Button TextButton(string text, string? icon = null)
    {
        var b = new Button { Text = text, Padding = new Thickness(12, 0), BackgroundColor = Colors.Transparent, BorderWidth = 0 };
        b.SetAppThemeColor(Button.TextColorProperty, Primary.L, Primary.D);
        if (icon is not null) { b.ImageSource = Glyph(icon, Primary); b.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6); }
        return b;
    }

    /// <summary>Square 48×48 icon-only button with a spoken description and tooltip.</summary>
    public static Button Icon(string glyph, string description, bool danger = false)
    {
        var b = new Button
        {
            Text = glyph, FontFamily = IconFont, FontSize = 22, Padding = 0,
            WidthRequest = Touch, HeightRequest = Touch, CornerRadius = 24,
            BackgroundColor = Colors.Transparent, BorderWidth = 0,
            FontAutoScalingEnabled = false, // a glyph in a fixed 48×48 box; large system text would clip it
        };
        var c = danger ? Error : OnSurfaceVariant;
        b.SetAppThemeColor(Button.TextColorProperty, c.L, c.D);
        SemanticProperties.SetDescription(b, description);
        ToolTipProperties.SetText(b, description);
        return b;
    }

    /// <summary>Assist chip, e.g. a quick-add suggestion.</summary>
    public static Button Chip(string text, string? icon = Icons.Add)
    {
        var b = new Button
        {
            Text = text, CornerRadius = 8, BorderWidth = 1, Padding = new Thickness(12, 6),
            MinimumHeightRequest = 40, FontSize = 14, BackgroundColor = Colors.Transparent,
            Margin = new Thickness(0, 4, 8, 4), // 40 high + 8 vertical spacing ≥ the 48 target
        };
        b.SetAppThemeColor(Button.BorderColorProperty, OutlineVariant.L, OutlineVariant.D);
        b.SetAppThemeColor(Button.TextColorProperty, OnSurface.L, OnSurface.D);
        if (icon is not null) { b.ImageSource = Glyph(icon, Primary, 16); b.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 4); }
        return b;
    }

    /// <summary>Small read-only tag, e.g. "Set" or "3 values".</summary>
    public static Border Tag(string text, bool accent = false)
    {
        var l = new Label { Text = text, FontSize = 12, FontAttributes = FontAttributes.Bold }.Fg(accent ? OnPrimaryContainer : OnSurfaceVariant);
        return new Border
        {
            Content = l, Padding = new Thickness(8, 3), StrokeThickness = 0, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
        }.Bg(accent ? PrimaryContainer : SurfaceVariant);
    }

    public static FlexLayout Wrap(params View[] children)
    {
        var f = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        foreach (var c in children)
        {
            // 8 dp between buttons, across and down when they wrap (M3 spacing), unless the caller set its own.
            if (c is Button && c.Margin == default) c.Margin = new Thickness(0, 0, 8, 8);
            f.Children.Add(c);
        }
        return f;
    }

    // ---- units ----
    /// <summary>"mm" or "in" for every length setting (remembered on this device).</summary>
    public static string Units
    {
        get => Preferences.Get("LengthUnit", "mm");
        set => Preferences.Set("LengthUnit", value);
    }

    /// <summary>Like <see cref="Stepper"/>, but the value is a length stored in mm and shown in the chosen unit.</summary>
    public static View LengthStepper(string label, string helper, Func<double> getMm, Action<double> setMm,
                                     double stepMm, double minMm, double maxMm, Func<double, string>? hintMm = null)
    {
        if (Units != "in")
            return Stepper(label, helper, getMm, setMm, stepMm, minMm, maxMm, "mm", stepMm < 1 ? "0.0" : "0.#", hintMm);
        const double mmPerIn = 25.4;
        var stepIn = stepMm >= 1 ? 0.05 : 0.01;
        return Stepper(label, helper, () => getMm() / mmPerIn, v => setMm(v * mmPerIn), stepIn,
                       Math.Round(minMm / mmPerIn, 3), Math.Round(maxMm / mmPerIn, 3), "in", "0.00#",
                       hintMm is null ? null : v => hintMm(v * mmPerIn));
    }

    /// <summary>A small "mm | in" switch; calls <paramref name="changed"/> after switching so the caller can rebuild.</summary>
    public static View UnitToggle(Action changed)
    {
        var mm = Chip("mm", icon: null);
        var inch = Chip("in", icon: null);
        void Paint()
        {
            foreach (var (b, on) in new[] { (mm, Units != "in"), (inch, Units == "in") })
            {
                var bg = on ? PrimaryContainer : (Colors.Transparent, Colors.Transparent);
                b.SetAppThemeColor(Button.BackgroundColorProperty, bg.Item1, bg.Item2);
                b.FontAttributes = on ? FontAttributes.Bold : FontAttributes.None;
            }
        }
        mm.Clicked += (_, _) => { if (Units == "mm") return; Units = "mm"; Paint(); changed(); };
        inch.Clicked += (_, _) => { if (Units == "in") return; Units = "in"; Paint(); changed(); };
        SemanticProperties.SetDescription(mm, "Show lengths in millimetres");
        SemanticProperties.SetDescription(inch, "Show lengths in inches");
        Paint();
        return Wrap(new Label { Text = "Units", VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 8, 0) }.Fg(OnSurfaceVariant), mm, inch);
    }

    /// <summary>A fixed prefix shown in front of an input (e.g. "1:" [500], "d" [45]); optional note after it.</summary>
    public static View Prefixed(string? prefix, View input, string? qrPrefix)
    {
        var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
        if (!string.IsNullOrEmpty(prefix))
            g.Add(new Label { Text = prefix, FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(OnSurfaceVariant), 0, 0);
        g.Add(input, 1, 0);
        if (string.IsNullOrEmpty(qrPrefix) || qrPrefix == prefix) return g;
        return new VerticalStackLayout { Spacing = 2, Children = { g, Secondary($"QR code: \"{qrPrefix}…\"", 12) } };
    }

    /// <summary>Labelled field block: label, control, optional helper text, and an error line.</summary>
    public static VerticalStackLayout Field(string label, View control, string? helper, out Label error, bool required = false)
    {
        error = ErrorText();
        var stack = new VerticalStackLayout { Spacing = 4, Children = { FieldLabel(label, required), control } };
        if (!string.IsNullOrWhiteSpace(helper)) stack.Add(Secondary(helper));
        stack.Add(error);
        SemanticProperties.SetDescription(control, label);
        return stack;
    }

    /// <summary>Label, −/value/+ row (typing works too), optional hint after the unit, and helper text.</summary>
    public static View Stepper(string label, string helper, Func<double> get, Action<double> set,
                                double step, double min, double max, string unit, string format, Func<double, string>? hint = null)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var entry = new Entry
        {
            Text = get().ToString(format, inv), Keyboard = Keyboard.Numeric,
            HorizontalTextAlignment = TextAlignment.Center, MinimumWidthRequest = 80,
        };
        SemanticProperties.SetDescription(entry, $"{label} in {unit}");
        var hintLabel = new Label { VerticalOptions = LayoutOptions.Center, Margin = new Thickness(8, 0, 0, 0) }.Fg(OnSurfaceVariant);
        void ShowHint() => hintLabel.Text = hint?.Invoke(get()) ?? "";
        ShowHint();
        entry.TextChanged += (_, a) =>
        {
            // Accept "0.5" and "0,5" whatever the phone's region.
            var t = (a.NewTextValue ?? "").Trim().Replace(',', '.');
            if (!double.TryParse(t, System.Globalization.NumberStyles.Float, inv, out var v) || v < min || v > max) return;
            set(Math.Round(v, 2));
            ShowHint();
        };
        // A value that was out of range or unreadable isn't used; show the value that is.
        entry.Unfocused += (_, _) => entry.Text = get().ToString(format, inv);
        string Next(int dir) => Math.Clamp(Math.Round(get() + dir * step, 2), min, max).ToString(format, inv);
        var minus = Icon("\ue15b", $"Decrease {label.ToLowerInvariant()}");
        var plus = Icon(Icons.Add, $"Increase {label.ToLowerInvariant()}");
        minus.Clicked += (_, _) => entry.Text = Next(-1);
        plus.Clicked += (_, _) => entry.Text = Next(+1);
        var row = Wrap(minus, entry, plus, new Label { Text = unit, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4, 0, 0, 0) }.Fg(OnSurfaceVariant), hintLabel);
        return new VerticalStackLayout { Spacing = 2, Children = { FieldLabel(label), row, Secondary(helper) } };
    }

}
