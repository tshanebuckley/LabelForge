using LabelForge.App.Services;
using LabelForge.Core.Jobs;

namespace LabelForge.App.UI;

/// <summary>
/// About this app: version, today's print counts (so you know which numbers the next labels get), the printer and
/// the shared library.
/// </summary>
public sealed class AboutPage : TabView
{
    private readonly PrintStats _stats;
    private readonly IPrinterService _printer;
    private readonly GitHubLibraryService _github;
    private readonly CloudConfig _config;
    private readonly TemplateRepository _templates;
    private readonly VerticalStackLayout _body = new() { Spacing = 16, Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 24), MaximumWidthRequest = 900 };
    private readonly Label _nextPage = Theme.Body("");
    private int _pageLookup; // the latest lookup wins

    public AboutPage(PrintStats stats, IPrinterService printer, GitHubLibraryService github, CloudConfig config, TemplateRepository templates)
    {
        _stats = stats; _printer = printer; _github = github; _config = config; _templates = templates;
        Title = "About";
        this.Bg(Theme.Background);
        Content = new ScrollView { Content = _body };
        _stats.Changed += () => MainThread.BeginInvokeOnMainThread(() => { if (_visible) Build(); });
    }

    private bool _visible;
    public override void OnShown() { _visible = true; Build(); }
    public override void OnHidden() => _visible = false;

    private void Build()
    {
        _body.Children.Clear();
        _body.Add(Theme.Title("LabelForge"));

        // ---- app
        _body.Add(Section("App",
            Row("Version", $"{AppInfo.Current.VersionString} (build {AppInfo.Current.BuildString})"),
            Row("Device", $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, {DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}"),
            Row("Templates on this phone", Safe(() => _templates.List().Count.ToString())),
            Link("Releases on GitHub", "https://github.com/tshanebuckley/LabelForge/releases")));

        // ---- today
        var today = DateTime.Now;
        var last = _stats.LastPrint;
        _body.Add(Section($"Today ({today:ddd d MMM yyyy})",
            Row("Labels printed on this phone", _stats.LabelsToday.ToString()),
            Row("Print runs", _stats.RunsToday.ToString()),
            Row("Last print", last is { } t ? (t.Date == today.Date ? t.ToString("HH:mm") : t.ToString("yyyy-MM-dd HH:mm")) : "none yet"),
            Row("Labels printed in total", _stats.LabelsTotal.ToString()),
            Theme.Secondary("Counted when the Print button finishes; calibration and test labels aren't counted.")));

        // ---- label pages (QR links): the day's running number is shared by every phone that prints to the library
        var pages = new VerticalStackLayout { Spacing = 6 };
        if (_github.HasStore)
        {
            var refresh = Theme.TextButton("Check again", Theme.Icons.Refresh);
            refresh.HorizontalOptions = LayoutOptions.Start;
            refresh.Clicked += (_, _) => _ = LookUpNextPageAsync();
            pages.Add(_nextPage);
            pages.Add(Theme.Secondary($"Label pages for QR links are numbered per day in {_config.StoreRepo} (folder {LabelPages.DayFolder(today)}), across all phones. The next labels you print with links get these numbers."));
            pages.Add(refresh);
            _ = LookUpNextPageAsync();
        }
        else pages.Add(Theme.Secondary("Not set up. QR codes that link to a page need a library for label pages (Templates → Shared library → Library settings, then choose it under the QR code switch)."));
        _body.Add(Section("Label pages (QR links) today", pages));

        // ---- printer
        var printer = new List<View>();
        if (_printer.IsConnected)
        {
            printer.Add(Row("Connected to", _printer.PrinterName ?? "printer"));
            if (_printer.Model is { } m) printer.Add(Row("Model", m));
            printer.Add(Row("Resolution", $"{_printer.Dpi} dpi"));
            if (_printer.TapeWidthMm is { } w) printer.Add(Row("Tape", $"{_printer.SupplyName ?? "loaded"}, {w:0.##} mm" + (_printer.PrintableWidthMm is { } b ? $" (prints the middle {b:0.##} mm, {_printer.PrintableWidthSource})" : "")));
            if (_printer.TapePercent is { } p) printer.Add(Row("Tape left", $"{p}%"));
            if (_printer.BatteryPercent is { } bat) printer.Add(Row("Battery", $"{bat}%"));
        }
        else printer.Add(Row("Printer", _printer.LastPrinterName is { } n ? $"not connected (last: {n})" : "not connected"));
        _body.Add(Section("Printer", printer.ToArray()));

        // ---- lablink (desktop link)
        var logButton = Theme.TextButton("Open the lablink log", null);
        logButton.HorizontalOptions = LayoutOptions.Start;
        logButton.Clicked += async (_, _) => await Navigation.PushModalAsync(new LinkLogPage(), animated: false);
        var lastLog = LinkLog.Snapshot().LastOrDefault();
        _body.Add(Section("Desktop link (lablink)",
#if ANDROID
            Row("Now", LinkService.Current.Phase switch
            {
                LinkPhase.Waiting => $"waiting for {LinkService.Current.App} to connect",
                LinkPhase.Connected or LinkPhase.Sending => $"linked to {LinkService.Current.App} (sent {LinkService.Current.Sent})",
                _ => "not linked",
            }),
#endif
            Row("Last log entry", lastLog ?? "none"),
            Theme.Secondary("Each step of linking to a desktop program and sending labels is logged, with times."),
            logButton));

        // ---- library
        _body.Add(Section("Shared library",
            Row("Templates", Where(LibraryFlag.Templates)),
            Row("Modules", Where(LibraryFlag.Conditions)),
            Row("Label store", Where(LibraryFlag.Labels)),
            Row("GitHub", _github.AccountUser is { } who ? $"connected as {who}" : "not connected"),
            Row("QR link style", _config.PagesLinks ? "GitHub Pages (shorter)" : "github.com")));
    }

    private string Where(string kind) =>
        _github.Has(kind) ? _github.RepoFor(kind) + (_github.CanSave(kind) ? " (linked)" : " (not linked)") : "not set";

    private async Task LookUpNextPageAsync()
    {
        var mine = ++_pageLookup;
        _nextPage.Text = "Next label page: checking GitHub…";
        try
        {
            var next = await _github.NextPageCountAsync(DateTime.Now);
            if (mine != _pageLookup) return;
            var done = next - 1;
            _nextPage.Text = $"Next label page: {next.ToString(new string('0', LabelPages.CountDigits))}  ({done} page{(done == 1 ? "" : "s")} so far today)";
        }
        catch (Exception ex)
        {
            if (mine == _pageLookup) _nextPage.Text = "Next label page: couldn't check GitHub (" + ex.Message + ")";
        }
    }

    private static string Safe(Func<string> f) { try { return f(); } catch { return "?"; } }

    private static View Section(string title, params View[] rows)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(Theme.SectionTitle(title));
        foreach (var r in rows) stack.Add(r);
        return Theme.Card(stack);
    }

    private static View Row(string name, string value)
    {
        var g = new Grid { ColumnDefinitions = { new(new GridLength(2, GridUnitType.Star)), new(new GridLength(3, GridUnitType.Star)) }, ColumnSpacing = 12 };
        g.Add(new Label { Text = name, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurfaceVariant), 0, 0);
        g.Add(new Label { Text = value, LineBreakMode = LineBreakMode.WordWrap, FontAttributes = FontAttributes.Bold }.Fg(Theme.OnSurface), 1, 0);
        SemanticProperties.SetDescription(g, $"{name}: {value}");
        return g;
    }

    private static View Link(string text, string url)
    {
        var b = Theme.TextButton(text, Theme.Icons.OpenInNew);
        b.HorizontalOptions = LayoutOptions.Start;
        b.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri(url));
        return b;
    }
}
