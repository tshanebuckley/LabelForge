using LabelForge.App.Services;

namespace LabelForge.App.UI;

/// <summary>
/// App frame: a simple tab bar across the top and the selected screen below.
/// The highlight moves instantly (no transition), and the same bar works on Android and Windows.
/// Editors open on top via the surrounding NavigationPage.
/// </summary>
public sealed class RootPage : ContentPage
{
    public static RootPage? Current { get; private set; }

    private readonly RunRepository _runs;

    private readonly TabView[] _tabs;
    private readonly (string Icon, string Title)[] _meta;
    private readonly Grid _bar = new() { ColumnSpacing = 0 };
    private readonly List<(Button Button, BoxView Indicator)> _buttons = new();
    private readonly ContentView _host = new();
    private int _selected = -1;
    private readonly GitHubLibraryService _github;
    private readonly DataRepos _data;
    private readonly AppState _state;

    public RootPage(JobPage print, ConditionsPage conditions, TemplatesPage templates, PrinterPage printer, AboutPage about,
                    TemplateRepository templateRepo, ConditionRepository conditionRepo, GitHubLibraryService github, DataRepos data, AppState state,
                    RunRepository runs)
    {
        _runs = runs;
        _github = github;
        _data = data;
        _state = state;
        Current = this;
        Title = "LabelForge";
        NavigationPage.SetHasNavigationBar(this, false);
        this.Bg(Theme.Background);

        _tabs = new TabView[] { print, conditions, templates, printer, about };
        _meta = new[] { (Theme.Icons.Print, "Print"), (Theme.Icons.Science, "Conditions"), (Theme.Icons.Label, "Templates"), (Theme.Icons.Bluetooth, "Printer"), (Theme.Icons.Info, "About") };

        for (var i = 0; i < _tabs.Length; i++)
        {
            var index = i;
            _bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var button = new Button
            {
                Text = _meta[i].Title, CornerRadius = 0, BorderWidth = 0, FontSize = 15,
                MinimumHeightRequest = 52, Padding = new Thickness(4, 0), BackgroundColor = Colors.Transparent,
                ImageSource = new FontImageSource { Glyph = _meta[i].Icon, FontFamily = Theme.IconFont, Size = 20 },
                ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8),
            };
            var key = i < 4 ? i + 1 : i + 2; // Ctrl+5 is Scan
            SemanticProperties.SetDescription(button, $"{_meta[i].Title} tab (Ctrl+{key})");
            ToolTipProperties.SetText(button, $"{_meta[i].Title} (Ctrl+{key})");
            button.Clicked += (_, _) => ShowTab(index);
            var indicator = new BoxView { HeightRequest = 3, VerticalOptions = LayoutOptions.End, IsVisible = false };
            indicator.SetAppThemeColor(BoxView.ColorProperty, Theme.Primary.L, Theme.Primary.D);
            _bar.Add(button, i, 0);
            _bar.Add(indicator, i, 0);
            _buttons.Add((button, indicator));
        }
#if ANDROID
        // Scan: read a label's QR code inside the app (phone camera apps web-search plain text).
        _bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        var scan = Theme.Icon(Theme.Icons.Scan, "Scan a label's QR code (Ctrl+5)");
        ToolTipProperties.SetText(scan, "Scan a label (Ctrl+5)");
        scan.VerticalOptions = LayoutOptions.Center;
        scan.Clicked += async (_, _) => await OpenScanAsync(templateRepo, conditionRepo);
        _bar.Add(scan, _tabs.Length, 0);
        Shortcuts.Handler += cmd =>
        {
            if (cmd != Shortcuts.Scan || Navigation.ModalStack.Count > 0) return false;
            _ = OpenScanAsync(templateRepo, conditionRepo);
            return true;
        };
#endif
        _bar.Bg(Theme.Surface);

        var divider = new BoxView { HeightRequest = 1 }.Bg(Theme.OutlineVariant);
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(_bar, 0, 0);
        root.Add(divider, 0, 1);
        root.Add(_host, 0, 2);
        Content = root;

        Shortcuts.Handler += cmd =>
        {
            var index = cmd switch
            {
                Shortcuts.TabPrint => 0, Shortcuts.TabConditions => 1, Shortcuts.TabTemplates => 2, Shortcuts.TabPrinter => 3, Shortcuts.TabAbout => 4, _ => -1,
            };
            if (index < 0) return false;
            ShowTab(index);
            return true;
        };

        ShowTab(0);
    }

#if ANDROID
    private async Task OpenScanAsync(TemplateRepository t, ConditionRepository c) =>
        await Navigation.PushModalAsync(new ScanPage(t, c, _github, _data, OpenJob, _runs.FindLabItem), animated: false);

    /// <summary>A job from another program was scanned: show it on the Print tab.</summary>
    private void OpenJob(LabDomain.Doc job)
    {
        ShowTab(0);
        _state.OpenJob(job);
    }
#endif

    private bool? _iconOnly;

    /// <summary>On narrow screens (phone upright) tabs show icons only; names stay as tooltips and screen-reader text.</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        var iconOnly = width < 560;
        if (iconOnly == _iconOnly) return;
        _iconOnly = iconOnly;
        for (var i = 0; i < _buttons.Count; i++)
        {
            var b = _buttons[i].Button;
            b.Text = iconOnly ? "" : _meta[i].Title;
            ((FontImageSource)b.ImageSource).Size = iconOnly ? 26 : 20;
            b.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, iconOnly ? 0 : 8);
        }
    }

    public void ShowTab(int index)
    {
        if (index == _selected) return;
        if (_selected >= 0) _tabs[_selected].OnHidden();
        _selected = index;
        _host.Content = _tabs[index];
        for (var i = 0; i < _buttons.Count; i++)
        {
            var (b, ind) = _buttons[i];
            var on = i == index;
            ind.IsVisible = on;   // instant highlight, no animation
            var fg = on ? Theme.Primary : Theme.OnSurfaceVariant;
            b.SetAppThemeColor(Button.TextColorProperty, fg.L, fg.D);
            ((FontImageSource)b.ImageSource).SetAppThemeColor(FontImageSource.ColorProperty, fg.L, fg.D);
            b.FontAttributes = on ? FontAttributes.Bold : FontAttributes.None;
        }
        _tabs[index].OnShown();
    }

    // Pages pushed on top (editors) return here; let the visible tab refresh.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_selected >= 0) _tabs[_selected].OnShown();
    }

    protected override void OnDisappearing()
    {
        if (_selected >= 0) _tabs[_selected].OnHidden();
        base.OnDisappearing();
    }
}
