using LabelForge.App.Services;
using LabelForge.Core.Jobs;

namespace LabelForge.App.UI;

/// <summary>
/// Saved runs: save what's on the Print screen, open an earlier run to print it again or start from it, delete.
/// Runs live on this phone; a copy can go to Google Drive or anywhere else Android's Save screen offers.
/// </summary>
public sealed class RunsPage : ContentPage
{
    private readonly RunRepository _runs;
    private readonly Func<string, SavedRun?> _capture;
    private readonly Func<SavedRun, Task> _open;
    private readonly Action<SavedRun> _saved;
    private string? _currentRunId;
    private string _currentRunName;
    private readonly ContentView _saveHost = new();
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };
    private readonly Label _listStatus = Theme.Secondary("");
    private readonly Entry _filter = new() { Placeholder = "Search saved runs" };
    private readonly Button _import = Theme.Outlined("Open from Google Drive or a file…", Theme.Icons.CloudDownload);
    private List<RunRepository.Entry> _entries = new();

    /// <param name="capture">Makes a run from the Print screen with the given name (null if nothing to save).</param>
    /// <param name="open">Loads a run into the Print screen.</param>
    /// <param name="saved">Told which run was saved (the Print screen then holds that run).</param>
    public RunsPage(RunRepository runs, Func<string, SavedRun?> capture, Func<SavedRun, Task> open, Action<SavedRun> saved,
                    string? currentRunId, string defaultName)
    {
        _runs = runs; _capture = capture; _open = open; _saved = saved; _currentRunId = currentRunId; _currentRunName = defaultName;
        _saveHost.Content = SaveCard();
        this.Bg(Theme.Background);

        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await Navigation.PopModalAsync(animated: false);
        var refresh = Theme.Icon(Theme.Icons.Refresh, "Refresh the list");
        refresh.Clicked += (_, _) => Refresh();
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(4, 4, 4, 0) };
        top.Add(close, 0, 0);
        top.Add(new Label { Text = "Saved runs", FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface), 1, 0);
        top.Add(refresh, 2, 0);

        _filter.TextChanged += (_, _) => Render();
        SemanticProperties.SetDescription(_filter, "Search saved runs");
        _import.Clicked += async (_, _) => await ImportAsync();
        ToolTipProperties.SetText(_import, "Opens Android's file picker: Google Drive, Downloads, OneDrive…");

        var body = new VerticalStackLayout
        {
            Padding = new Thickness(16, 8, 16 + Theme.ScrollGutter, 24), Spacing = 12, MaximumWidthRequest = 900,
            Children = { _saveHost, Theme.SectionTitle("Open a saved run"), _import, _filter, _listStatus, _list },
        };
        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        root.Add(top, 0, 0);
        root.Add(new ScrollView { Content = body }, 0, 1);
        Content = root;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Shortcuts.Handler += OnShortcut;
        Refresh();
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
        var status = Theme.Secondary("");
        // One filled main action: "Update this run" when a saved run is open, otherwise "Save".
        var update = Theme.FilledButton("Update this run", Theme.Icons.Save);
        update.IsVisible = _currentRunId is not null;
        var saveNew = _currentRunId is null ? Theme.FilledButton("Save", Theme.Icons.Save) : Theme.Outlined("Save as new", Theme.Icons.Add);
        var copy = Theme.Outlined("Save to Google Drive or a file…", Theme.Icons.CloudUpload);
        ToolTipProperties.SetText(copy, "Opens Android's Save screen: pick Google Drive, OneDrive, Downloads…");

        async Task Save(bool asNew, bool newCopy)
        {
            var n = (name.Text ?? "").Trim();
            if (n.Length == 0) { Say(status, "Give the run a name.", error: true); return; }
            var run = _capture(n);
            if (run is null) { Say(status, "Nothing to save: pick a template first.", error: true); return; }
            // "Update this run" keeps the open run's id (and its copy); everything else is a new run.
            if (!asNew && _currentRunId is not null) run.Id = _currentRunId;
            saveNew.IsEnabled = update.IsEnabled = copy.IsEnabled = false;
            Say(status, "Saving…");
            var problem = await _runs.SaveAsync(run, newCopy);
            _saved(run);
            _currentRunId = run.Id;
            _currentRunName = run.Name;
            var message = problem is not null ? "Saved on this phone, but " + problem
                : newCopy ? "Saved on this phone, plus the copy if you picked a place." : "Saved on this phone (and its copy, if it has one).";
            _saveHost.Content = SaveCard(); // now showing "Update this run" for the run just saved
            if (_saveHost.Content is Border b && b.Content is VerticalStackLayout v && v.Children.LastOrDefault() is Label l)
                Say(l, message, error: problem is not null);
            Refresh();
        }
        saveNew.Clicked += async (_, _) => await Save(asNew: true, newCopy: false);
        update.Clicked += async (_, _) => await Save(asNew: false, newCopy: false);
        copy.Clicked += async (_, _) => await Save(asNew: _currentRunId is null, newCopy: true);

        return Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Save what's on the Print screen"),
                Theme.Secondary("Keeps the template, every value, the on/off switches and the label settings, so you can print the same labels again or start the next run from them."),
                Theme.Field("Name", name, null, out _, required: true),
                Theme.Wrap(update, saveNew, copy),
                Theme.Secondary("\"Save to Google Drive\" keeps the run on this phone and puts a copy where you choose. If Drive isn't shown in the screen that opens, tap ☰ (top left) and choose it; Android remembers. Saving the run again updates that copy too."),
                DriveAppNote(),
                status,
            },
        });
    }

    /// <summary>Drive only appears in Android's Save/Open screens through the Google Drive app; say so if it's missing.</summary>
    private static View DriveAppNote()
    {
#if ANDROID
        try
        {
            Android.App.Application.Context.PackageManager!.GetPackageInfo("com.google.android.apps.docs", 0);
            return new ContentView { IsVisible = false };
        }
        catch
        {
            var get = Theme.TextButton("Get Google Drive", Theme.Icons.OpenInNew);
            get.Clicked += async (_, _) =>
            {
                try { await Launcher.Default.OpenAsync(new Uri("market://details?id=com.google.android.apps.docs")); }
                catch { await Launcher.Default.OpenAsync(new Uri("https://play.google.com/store/apps/details?id=com.google.android.apps.docs")); }
            };
            return new VerticalStackLayout
            {
                Children = { Theme.Secondary("The Google Drive app isn't installed, so Drive won't appear. Downloads and other storage still work."), get },
            };
        }
#else
        return new ContentView { IsVisible = false };
#endif
    }

    private static void Say(Label label, string text, bool error = false)
    {
        label.Text = text;
        label.Fg(error ? Theme.Error : Theme.OnSurfaceVariant);
    }

    private void Refresh()
    {
        // Phone files first (fast), then where each copy lives (may ask Drive) in the background.
        _entries = _runs.List();
        Say(_listStatus, _entries.Count == 0 ? "No saved runs on this phone yet." : "Saved on this phone.");
        Render();
        if (_entries.All(e => e.CopyLink is null)) return;
        _ = Task.Run(() => _runs.List(describeCopies: true)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) MainThread.BeginInvokeOnMainThread(() => { _entries = t.Result; Render(); });
        }, TaskScheduler.Default);
    }

    private async Task ImportAsync()
    {
        try
        {
            var run = await _runs.ImportAsync();
            if (run is null) return;
            await Navigation.PopModalAsync(animated: false);
            await OpenAfterCloseAsync(run);
        }
        catch (Exception ex) { await DisplayAlertAsync("Couldn't open that file", ex.Message, "OK"); }
    }

    /// <summary>This screen is closed by now, so a problem is shown on the main window.</summary>
    private async Task OpenAfterCloseAsync(SavedRun run)
    {
        try { await _open(run); }
        catch (Exception ex)
        {
            if (Application.Current?.Windows.FirstOrDefault()?.Page is { } main)
                await main.DisplayAlertAsync("Couldn't open the run", ex.Message, "OK");
        }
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
            SavedRun run;
            try { run = await _runs.LoadAsync(e); }
            catch (Exception ex)
            {
                open.IsEnabled = true;
                await DisplayAlertAsync("Couldn't open the run", ex.Message, "OK");
                return;
            }
            await Navigation.PopModalAsync(animated: false);
            await OpenAfterCloseAsync(run);
        };
        var delete = Theme.Icon(Theme.Icons.Delete, $"Delete {e.Name}", danger: true);
        delete.Clicked += async (_, _) => await DeleteAsync(e);

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = e.Name, FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface),
                Theme.Secondary(string.Join(" · ", new[] { e.TemplateName, when }.Where(s => s.Length > 0))),
                Theme.Secondary(e.Summary),
            },
        };
        if (e.CopyDescription is not null) text.Add(Theme.Secondary("Copy: " + e.CopyDescription));
        if (e.RunId == _currentRunId) text.Add(new HorizontalStackLayout { Children = { Theme.Tag("Open now", accent: true) } });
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
        const string both = "Delete here and the copy";
        string? choice;
        if (e.CopyDescription is null)
            choice = await DisplayAlertAsync($"Delete \"{e.Name}\"?", "It's removed from this phone and can't be restored.", "Delete", "Cancel") ? phone : null;
        else
            choice = await DisplayActionSheetAsync($"Delete \"{e.Name}\"? (copy: {e.CopyDescription})", "Cancel", null, phone, both);
        if (choice is null or "Cancel") return;
        if (choice == both && !await _runs.DeleteCopyAsync(e))
            await DisplayAlertAsync("Copy not deleted", $"{e.CopyDescription} doesn't let other apps delete files. Delete it there (for example in the Drive app).", "OK");
        _runs.DeleteFromPhone(e);
        Refresh();
    }
}
