using LabelForge.App.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace LabelForge.App.UI;

/// <summary>The lablink log: every step of linking to a desktop program, newest at the bottom, live while open.
/// Copy or share it to see where a link stopped.</summary>
public sealed class LinkLogPage : ContentPage
{
    private readonly Label _text = new() { FontFamily = "monospace", FontSize = 12, LineBreakMode = LineBreakMode.WordWrap };
    private readonly ScrollView _scroll;

    public LinkLogPage()
    {
        Title = "lablink log";
        this.Bg(Theme.Background);
        _text.Fg(Theme.OnSurface);

        var close = Theme.TextButton("Close", null);
        close.Clicked += async (_, _) => await Navigation.PopModalAsync(animated: false);
        var copy = Theme.TextButton("Copy", null);
        copy.Clicked += async (_, _) => { await Clipboard.Default.SetTextAsync(LinkLog.Text()); copy.Text = "Copied"; };
        var share = Theme.TextButton("Share", null);
        share.Clicked += async (_, _) =>
        {
            try { await Share.Default.RequestAsync(new ShareFileRequest("lablink log", new ShareFile(LinkLog.PathName, "text/plain"))); }
            catch (Exception e) { await DisplayAlertAsync("Couldn't share", e.Message, "OK"); }
        };
        var clear = Theme.TextButton("Clear", null);
        clear.Clicked += async (_, _) =>
        {
            if (await DisplayAlertAsync("Clear the log?", "The lablink log on this phone is emptied.", "Clear", "Cancel")) LinkLog.Clear();
        };

        var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(16, 8, 8, 0) };
        top.Add(Theme.Title("lablink log"), 0, 0);
        top.Add(close, 1, 0);
        var actions = new HorizontalStackLayout { Spacing = 4, Padding = new Thickness(8, 0), Children = { copy, share, clear } };
        var help = Theme.Secondary("Scanning the desktop's code starts the link: the phone advertises over Bluetooth until the desktop connects and both check the code (\"Handshake done\"). Every label is then sent over that same link until you unlink, the code expires, or a minute passes without messages.");
        help.Margin = new Thickness(16, 0);

        _scroll = new ScrollView { Content = _text, Padding = new Thickness(16, 8, 16, 24) };
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) }, RowSpacing = 4 };
        root.Add(top, 0, 0);
        root.Add(help, 0, 1);
        root.Add(actions, 0, 2);
        root.Add(_scroll, 0, 3);
        Content = root;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LinkLog.Changed += OnChanged;
        Refresh();
    }

    protected override void OnDisappearing()
    {
        LinkLog.Changed -= OnChanged;
        base.OnDisappearing();
    }

    private void OnChanged() => MainThread.BeginInvokeOnMainThread(Refresh);

    private void Refresh()
    {
        var lines = LinkLog.Snapshot();
        _text.Text = lines.Count == 0 ? "Nothing yet. Scan a desktop program's lablink code in Scan." : string.Join("\n", lines);
        Dispatcher.Dispatch(async () => { try { await _scroll.ScrollToAsync(_text, ScrollToPosition.End, false); } catch { } });
    }
}
