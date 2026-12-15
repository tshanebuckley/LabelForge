using System.ComponentModel;
using LabelForge.App.Services;
using LabelForge.Core.Layout;

namespace LabelForge.App.UI;

/// <summary>
/// Full-screen look at the labels of a print job, one at a time: swipe left/right (touch), the ‹ › buttons,
/// or the arrow keys on a docked keyboard. Esc or × closes. Images are rendered only when shown.
/// Opens on the Brady Printer Preview (Brady's own preview of the strip as it will be sent) when the printer is
/// connected; the button at the top switches to LabelForge's preview and back.
/// </summary>
public sealed class LabelViewerPage : ContentPage
{
    private const double ViewerDpi = 600;

    private readonly List<Item> _items;
    private readonly CarouselView _carousel;
    private readonly Label _position = new() { FontSize = 16, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label _details = new() { FontSize = 13, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Button _prev = Theme.Icon("", "Previous label (←)");
    private readonly Button _next = Theme.Icon("", "Next label (→)");
    private readonly int _start;

    public sealed class Item : INotifyPropertyChanged
    {
        private readonly Func<byte[]> _render;
        private ImageSource? _image;
        private ImageSource? _shown;
        private string _caption = "";
        public Item(int number, LabelLayout label, int strip, Strip stripObj, Func<byte[]> render)
        { Number = number; Label = label; Strip = strip; StripObj = stripObj; _render = render; }
        public int Number { get; }
        public int Strip { get; }
        public Strip StripObj { get; }
        public LabelLayout Label { get; }
        public string Lines => string.Join("\n", Label.Ops.OfType<TextOp>().Select(t => t.Text));

        /// <summary>LabelForge's drawing of this label (rendered on first use).</summary>
        private ImageSource Ours => _image ??= ImageSource.FromStream(() => new MemoryStream(_render()));

        /// <summary>What the page shows now, and the line above it.</summary>
        public ImageSource? Shown { get => _shown; private set { _shown = value; Changed(nameof(Shown)); } }
        public string Caption { get => _caption; private set { _caption = value; Changed(nameof(Caption)); } }

        public void ShowOurs()
        {
            Shown = Ours;
            Caption = "LabelForge preview · red text past the dashed line is cut off";
        }

        public void ShowBradyLoading() { Shown = null; Caption = "Brady Printer Preview · asking Brady's software…"; }

        public void ShowBrady(byte[]? png, string labels)
        {
            Shown = png is null ? null : ImageSource.FromStream(() => new MemoryStream(png));
            Caption = png is null
                ? "Brady Printer Preview · Brady's software gave no preview (see Printer → Connection log)"
                : $"Brady Printer Preview · strip {Strip} ({labels}) as Brady's software will print it";
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private readonly Func<Strip, Task<byte[]?>>? _bradyPreview;
    private readonly Dictionary<Strip, byte[]?> _bradyCache = new();
    private readonly Button _mode = Theme.Tonal("", null);
    private bool _brady;
    private bool _loading, _loadAgain;

    /// <param name="bradyPreview">Brady's preview of a strip as it would be sent; null when the printer isn't connected.</param>
    public LabelViewerPage(PrintPlan plan, StripRenderer renderer, int startIndex, Func<Strip, Task<byte[]?>>? bradyPreview = null)
    {
        _bradyPreview = bradyPreview;
        _brady = bradyPreview is not null;
        Title = "Labels";
        this.Bg(Theme.Background);
        _position.Fg(Theme.OnSurface);
        _details.Fg(Theme.OnSurfaceVariant);

        _items = new List<Item>();
        var n = 0;
        for (var s = 0; s < plan.Strips.Count; s++)
            foreach (var (label, _) in plan.Strips[s].Labels)
            {
                var l = label;
                _items.Add(new Item(++n, l, s + 1, plan.Strips[s], () =>
                {
                    // One label at high resolution; any cut-off text is shown in red past the label's end.
                    using var bmp = renderer.RenderWithOverflow(l, ViewerDpi);
                    return StripRenderer.ToPng(bmp);
                }));
            }
        _start = Math.Clamp(startIndex, 0, Math.Max(0, _items.Count - 1));

        _carousel = new CarouselView
        {
            ItemsSource = _items,
            Loop = false,
            IsSwipeEnabled = true,
            PeekAreaInsets = 0,
            ItemTemplate = new DataTemplate(() =>
            {
                var img = new Image { Aspect = Aspect.AspectFit, Margin = new Thickness(12) };
                img.SetBinding(Image.SourceProperty, nameof(Item.Shown));
                var caption = new Label { FontSize = 13, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.WordWrap, Margin = new Thickness(24, 8, 24, 0) }.Fg(Theme.OnSurfaceVariant);
                caption.SetBinding(Label.TextProperty, nameof(Item.Caption));
                var paper = new Border
                {
                    Content = img, BackgroundColor = Colors.White, StrokeThickness = 1, Padding = 0,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
                    HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Center,
                    Margin = new Thickness(24, 8),
                }.WithStroke(Theme.OutlineVariant);
                var page = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
                page.Add(caption, 0, 0);
                page.Add(paper, 0, 1);
                return page;
            }),
        };
        _carousel.PositionChanged += (_, _) => UpdatePosition();

        _prev.Clicked += (_, _) => Go(-1);
        _next.Clicked += (_, _) => Go(+1);
        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await CloseAsync();

        _mode.Clicked += (_, _) => { _brady = !_brady; ApplyMode(); };
        _mode.HorizontalOptions = LayoutOptions.Start;
        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(16, 8), ColumnSpacing = 8 };
        top.Add(new VerticalStackLayout
        {
            Spacing = 4,
            Children = { _mode, new Label { Text = "Swipe, use ‹ ›, or the arrow keys", FontSize = 13 }.Fg(Theme.OnSurfaceVariant) },
        }, 0, 0);
        top.Add(close, 1, 0);

        var nav = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            Padding = new Thickness(16, 8, 16, 16), ColumnSpacing = 8,
        };
        nav.Add(_prev, 0, 0);
        nav.Add(new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center, Children = { _position, _details } }, 1, 0);
        nav.Add(_next, 2, 0);
        foreach (var b in new[] { _prev, _next }) { b.FontSize = 32; }

        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        root.Add(top, 0, 0);
        root.Add(_carousel, 0, 1);
        root.Add(nav, 0, 2);
        Content = root;

        ApplyMode();
        Loaded += (_, _) =>
        {
            _carousel.ScrollTo(_start, position: ScrollToPosition.Center, animate: false);
            _carousel.Position = _start;
            UpdatePosition();
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
    }

    protected override void OnDisappearing()
    {
        Shortcuts.Handler -= OnShortcut;
        base.OnDisappearing();
    }

    private bool OnShortcut(string cmd)
    {
        switch (cmd)
        {
            case Shortcuts.Previous: Go(-1); return true;
            case Shortcuts.Next: Go(+1); return true;
            case Shortcuts.Close: _ = CloseAsync(); return true;
            default: return false;
        }
    }

    private void Go(int delta)
    {
        var p = Math.Clamp(_carousel.Position + delta, 0, _items.Count - 1);
        if (p == _carousel.Position) return;
        _carousel.Position = p; // instant on button/key; swiping animates naturally
        UpdatePosition();
    }

    /// <summary>Shows every label in the current mode; Brady's previews load as labels come into view.</summary>
    private void ApplyMode()
    {
        if (_bradyPreview is null)
        {
            _brady = false;
            _mode.Text = "Brady Printer Preview: connect the printer";
            _mode.IsEnabled = false;
        }
        else _mode.Text = _brady ? "Show LabelForge preview" : "Show Brady Printer Preview";
        SemanticProperties.SetDescription(_mode, _mode.Text);
        foreach (var item in _items)
        {
            if (!_brady) item.ShowOurs();
            else if (_bradyCache.TryGetValue(item.StripObj, out var png)) item.ShowBrady(png, LabelRange(item.StripObj));
            else item.ShowBradyLoading();
        }
        _ = LoadCurrentAsync();
    }

    /// <summary>Fetches Brady's preview for the strip of the label in view (one request at a time).</summary>
    private async Task LoadCurrentAsync()
    {
        if (!_brady || _bradyPreview is null || _items.Count == 0) return;
        if (_loading) { _loadAgain = true; return; }
        _loading = true;
        try
        {
            do
            {
                _loadAgain = false;
                var item = _items[Math.Clamp(_carousel.Position, 0, _items.Count - 1)];
                if (_bradyCache.ContainsKey(item.StripObj)) continue;
                byte[]? png;
                try { png = await _bradyPreview(item.StripObj); } catch { png = null; }
                _bradyCache[item.StripObj] = png;
                if (!_brady) continue;
                foreach (var it in _items.Where(x => x.StripObj == item.StripObj)) it.ShowBrady(png, LabelRange(item.StripObj));
            } while (_loadAgain && _brady);
        }
        finally { _loading = false; }
    }

    /// <summary>"labels 4–6": the viewer's own numbers for the labels on this strip (as shown at the bottom).</summary>
    private string LabelRange(Strip strip)
    {
        var numbers = _items.Where(i => i.StripObj == strip).Select(i => i.Number).ToList();
        if (numbers.Count == 0) return "";
        return numbers.Count == 1 ? $"label {numbers[0]}" : $"labels {numbers.Min()}–{numbers.Max()}";
    }

    private void UpdatePosition()
    {
        _ = LoadCurrentAsync();
        if (_items.Count == 0) { _position.Text = "No labels"; return; }
        var i = Math.Clamp(_carousel.Position, 0, _items.Count - 1);
        var item = _items[i];
        _position.Text = $"Label {item.Number} of {_items.Count}";
        var cut = item.Label.Ops.OfType<TextOp>().Count(t => t.IsClipped);
        _details.Text = $"{item.Label.LengthMm:0.#} × {item.Label.WidthMm:0.##} mm · strip {item.Strip}" +
                        (cut > 0 ? $"\n⚠ {cut} line{(cut == 1 ? "" : "s")} cut off: the red part past the dashed line won't print." : "") +
                        $"\n{item.Lines}";
        _prev.IsEnabled = i > 0; _prev.Opacity = i > 0 ? 1 : 0.3;
        _next.IsEnabled = i < _items.Count - 1; _next.Opacity = _next.IsEnabled ? 1 : 0.3;
    }

    private Task CloseAsync() => Navigation.PopModalAsync(animated: false);
}
