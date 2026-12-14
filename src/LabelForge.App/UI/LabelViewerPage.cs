using LabelForge.App.Services;
using LabelForge.Core.Layout;

namespace LabelForge.App.UI;

/// <summary>
/// Full-screen look at the labels of a print job, one at a time: swipe left/right (touch), the ‹ › buttons,
/// or the arrow keys on a docked keyboard. Esc or × closes. Images are rendered only when shown.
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

    public sealed class Item
    {
        private readonly Func<byte[]> _render;
        private ImageSource? _image;
        public Item(int number, LabelLayout label, int strip, Func<byte[]> render) { Number = number; Label = label; Strip = strip; _render = render; }
        public int Number { get; }
        public int Strip { get; }
        public LabelLayout Label { get; }
        public ImageSource Image => _image ??= ImageSource.FromStream(() => new MemoryStream(_render()));
        public string Lines => string.Join("\n", Label.Ops.OfType<TextOp>().Select(t => t.Text));
    }

    public LabelViewerPage(PrintPlan plan, StripRenderer renderer, int startIndex)
    {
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
                _items.Add(new Item(++n, l, s + 1, () =>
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
                img.SetBinding(Image.SourceProperty, nameof(Item.Image));
                var paper = new Border
                {
                    Content = img, BackgroundColor = Colors.White, StrokeThickness = 1, Padding = 0,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
                    HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Center,
                    Margin = new Thickness(24, 8),
                }.WithStroke(Theme.OutlineVariant);
                return new Grid { Children = { paper } };
            }),
        };
        _carousel.PositionChanged += (_, _) => UpdatePosition();

        _prev.Clicked += (_, _) => Go(-1);
        _next.Clicked += (_, _) => Go(+1);
        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await CloseAsync();

        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(16, 8) };
        top.Add(new Label { Text = "Swipe, use ‹ ›, or the arrow keys", VerticalOptions = LayoutOptions.Center, FontSize = 13 }.Fg(Theme.OnSurfaceVariant), 0, 0);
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

    private void UpdatePosition()
    {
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
