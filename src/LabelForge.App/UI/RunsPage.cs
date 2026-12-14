using LabelForge.App.Services;
using LabelForge.Core.Jobs;

namespace LabelForge.App.UI;

/// <summary>
/// Saved runs: save what's on the Print screen, open an earlier run to print it again or start from it, delete.
/// Lists the runs on this phone and, when signed in, in Google Drive.
/// </summary>
public sealed class RunsPage : ContentPage
{
    private readonly RunRepository _runs;
    private readonly Func<string, SavedRun?> _capture;
    private readonly Func<SavedRun, Task> _open;
    private readonly string? _currentRunId;
    private readonly string _currentRunName;
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };
    private readonly Label _listStatus = Theme.Secondary("");
    private readonly Entry _filter = new() { Placeholder = "Search saved runs" };
    private List<RunRepository.Entry> _entries = new();

    /// <param name="capture">Makes a run from the Print screen with the given name (null if nothing to save).</param>
    /// <param name="open">Loads a run into the Print screen.</param>
    public RunsPage(RunRepository runs, Func<string, SavedRun?> capture, Func<SavedRun, Task> open,
                    string? currentRunId, string defaultName)
    {
        _runs = runs; _capture = capture; _open = open; _currentRunId = currentRunId; _currentRunName = defaultName;
        this.Bg(Theme.Background);

        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await Navigation.PopModalAsync(animated: false);
        var refresh = Theme.Icon(Theme.Icons.Refresh, "Refresh the list");
        refresh.Clicked += async (_, _) => await RefreshAsync();
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(4, 4, 4, 0) };
        top.Add(close, 0, 0);
        top.Add(new Label { Text = "Saved runs", FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface), 1, 0);
        top.Add(refresh, 2, 0);

        _filter.TextChanged += (_, _) => Render();
        SemanticProperties.SetDescription(_filter, "Search saved runs");

        var body = new VerticalStackLayout
        {
            Padding = new Thickness(16, 8, 16 + Theme.ScrollGutter, 24), Spacing = 12, MaximumWidthRequest = 900,
            Children = { SaveCard(), Theme.SectionTitle("Open a saved run"), _filter, _listStatus, _list },
        };
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(top, 0, 0);
        root.Add(new ScrollView { Content = body }, 0, 1);
        Content = root;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
        await RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        Shortcuts.Handler -= OnShortcut;
        base.OnDisappearing();
    }

    private bool OnShortcut(string cmd)
    {
        if (cmd != Shortcuts.Close) return false;
        _ = Navigation.PopModalAsync(animated: false);
        return true;
    }

    private View SaveCard()
    {
        var name = new Entry { Text = _currentRunName, Placeholder = "e.g. Ctx stain, batch 3", MaxLength = 80, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
        var toDrive = new CheckBox { IsChecked = _runs.Drive.IsSignedIn, IsEnabled = _runs.Drive.IsSignedIn };
        var driveLabel = Theme.Body(_runs.Drive.IsSignedIn ? "Also save to Google Drive" : "Google Drive: sign in on the Printer tab to keep runs there too");
        var status = Theme.Secondary("");
        var saveNew = Theme.FilledButton(_currentRunId is null ? "Save" : "Save as new", Theme.Icons.Save);
        var update = Theme.Tonal("Update this run", Theme.Icons.Save);
        update.IsVisible = _currentRunId is not null;

        async Task Save(bool asNew)
        {
            var n = (name.Text ?? "").Trim();
            if (n.Length == 0) { status.Text = "Give the run a name."; status.Fg(Theme.Error); return; }
            var run = _capture(n);
            if (run is null) { status.Text = "Nothing to save: pick a template first."; status.Fg(Theme.Error); return; }
            if (!asNew && _currentRunId is not null) run.Id = _currentRunId;
            saveNew.IsEnabled = update.IsEnabled = false;
            status.Text = "Saving…"; status.Fg(Theme.OnSurfaceVariant);
            var driveError = await _runs.SaveAsync(run, toDrive.IsChecked);
            saveNew.IsEnabled = update.IsEnabled = true;
            if (driveError is null) { status.Text = toDrive.IsChecked ? "Saved on this phone and in Drive." : "Saved on this phone."; }
            else { status.Text = "Saved on this phone. Drive: " + driveError; status.Fg(Theme.Error); }
            await RefreshAsync();
        }
        saveNew.Clicked += async (_, _) => await Save(asNew: true);
        update.Clicked += async (_, _) => await Save(asNew: false);

        return Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Save what's on the Print screen"),
                Theme.Secondary("Keeps the template, every value, the on/off switches and the label settings, so you can print the same labels again or start the next run from them."),
                Theme.Field("Name", name, null, out _, required: true),
                new HorizontalStackLayout { Spacing = 4, Children = { toDrive, driveLabel } },
                Theme.Wrap(update, saveNew),
                status,
            },
        });
    }

    private async Task RefreshAsync()
    {
        _listStatus.Text = _runs.Drive.IsSignedIn ? "Loading (phone and Drive)…" : "Loading…";
        _listStatus.Fg(Theme.OnSurfaceVariant);
        var (list, driveError) = await _runs.ListAllAsync();
        _entries = list;
        _listStatus.Text = driveError is not null ? "Google Drive: " + driveError
            : _entries.Count == 0 ? "No saved runs yet."
            : _runs.Drive.IsSignedIn ? "On this phone and in Google Drive." : "On this phone.";
        if (driveError is not null) _listStatus.Fg(Theme.Error);
        Render();
    }

    private void Render()
    {
        _list.Children.Clear();
        var q = (_filter.Text ?? "").Trim();
        foreach (var e in _entries.Where(e => q.Length == 0 || $"{e.Name} {e.TemplateName} {e.Summary}".Contains(q, StringComparison.OrdinalIgnoreCase)))
            _list.Add(Row(e));
    }

    private View Row(RunRepository.Entry e)
    {
        var when = e.SavedAtUtc == DateTime.MinValue ? "" : e.SavedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        var open = Theme.Tonal("Open", Theme.Icons.FolderOpen);
        open.Clicked += async (_, _) =>
        {
            open.IsEnabled = false;
            try
            {
                var run = await _runs.LoadAsync(e);
                await Navigation.PopModalAsync(animated: false);
                await _open(run);
            }
            catch (Exception ex)
            {
                open.IsEnabled = true;
                await DisplayAlert("Couldn't open the run", ex.Message, "OK");
            }
        };
        var delete = Theme.Icon(Theme.Icons.Delete, $"Delete {e.Name}", danger: true);
        delete.Clicked += async (_, _) => await DeleteAsync(e);

        var tags = new HorizontalStackLayout { Spacing = 6 };
        if (e.OnPhone) tags.Add(Theme.Tag("This phone"));
        if (e.InDrive) tags.Add(Theme.Tag("Drive", accent: true));
        if (e.RunId == _currentRunId) tags.Add(Theme.Tag("Open now", accent: true));

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = e.Name, FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface),
                Theme.Secondary(string.Join(" · ", new[] { e.TemplateName, when }.Where(s => s.Length > 0))),
                Theme.Secondary(e.Summary),
                tags,
            },
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 4 };
        g.Add(text, 0, 0);
        g.Add(open, 1, 0);
        g.Add(delete, 2, 0);
        open.VerticalOptions = delete.VerticalOptions = LayoutOptions.Center;
        return Theme.Card(g, 12);
    }

    private async Task DeleteAsync(RunRepository.Entry e)
    {
        const string phone = "Delete from this phone";
        const string drive = "Move to Google Drive's trash";
        const string both = "Both";
        var options = new List<string>();
        if (e.OnPhone) options.Add(phone);
        if (e.InDrive) options.Add(drive);
        if (e.OnPhone && e.InDrive) options.Add(both);
        var choice = options.Count == 1
            ? (await DisplayAlert($"Delete \"{e.Name}\"?",
                  e.OnPhone ? "It's removed from this phone and can't be restored." : "It goes to Drive's trash, where you can restore it for 30 days.",
                  "Delete", "Cancel") ? options[0] : null)
            : await DisplayActionSheet($"Delete \"{e.Name}\"", "Cancel", null, options.ToArray());
        if (choice is null or "Cancel") return;
        try
        {
            if (choice is phone or both) _runs.DeleteLocal(e);
            if (choice is drive or both) await _runs.DeleteFromDriveAsync(e);
        }
        catch (Exception ex) { await DisplayAlert("Couldn't delete", ex.Message, "OK"); }
        await RefreshAsync();
    }
}
