using LabelForge.App.Services;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>Browse the shared GitHub library and import templates or conditions.</summary>
public sealed class LibraryPage : ContentPage
{
    private readonly GitHubLibraryService _github;
    private readonly TemplateRepository _templates;
    private readonly ConditionRepository _conditions;
    private readonly AppState _state;
    private readonly DataRepos _data;
    private readonly string _kind; // "templates" or "conditions"
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };
    private readonly Label _status = Theme.Secondary("Loading…");
    private readonly Label _source = Theme.Secondary("");

    public LibraryPage(GitHubLibraryService github, TemplateRepository templates, ConditionRepository conditions, DataRepos data, AppState state, string kind)
    {
        _github = github; _templates = templates; _conditions = conditions; _data = data; _state = state; _kind = kind;
        this.Bg(Theme.Background);
        var close = Theme.Icon(Theme.Icons.Close, "Close (Esc)");
        close.Clicked += async (_, _) => await Navigation.PopModalAsync(animated: false);
        var refresh = Theme.Icon(Theme.Icons.Refresh, "Refresh");
        refresh.Clicked += async (_, _) => await LoadAsync();
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, Padding = new Thickness(4, 4, 4, 0) };
        top.Add(close, 0, 0);
        top.Add(new Label { Text = kind == "templates" ? "Shared templates" : "Shared conditions", FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }.Fg(Theme.OnSurface), 1, 0);
        top.Add(refresh, 2, 0);
        var body = new VerticalStackLayout
        {
            Padding = new Thickness(16, 8, 16 + Theme.ScrollGutter, 24), Spacing = 12, MaximumWidthRequest = 900,
            Children = { SettingsSection(), _source, _status, _list },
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
        await LoadAsync();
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

    /// <summary>
    /// Library settings (repository + GitHub connection) live here, next to what they're for. Open until a
    /// repository is set; afterwards one line says which library and whether publishing is possible.
    /// </summary>
    private View SettingsSection()
    {
        var settings = new LibrarySettingsView(_github.Config, _github, _data) { IsVisible = !_github.Has(_kind) };
        settings.Changed += async () => await LoadAsync();
        var toggle = Theme.TextButton("Library settings", Theme.Icons.Settings);
        toggle.Clicked += (_, _) => settings.IsVisible = !settings.IsVisible;
        SemanticProperties.SetDescription(toggle, "Show or hide library settings: repository and GitHub connection");
        return new VerticalStackLayout { Spacing = 4, Children = { toggle, settings } };
    }

    private async Task LoadAsync()
    {
        _list.Children.Clear();
        if (!_github.Has(_kind))
        {
            _source.Text = "";
            _status.Text = _kind == "conditions"
                ? "Choose a modules library in Library settings above (a library that holds modules)."
                : "Choose a templates library in Library settings above (a library that holds templates).";
            _status.Fg(Theme.OnSurfaceVariant);
            return;
        }
        _source.Text = $"From github.com/{_github.RepoFor(_kind)}. Importing adds a copy to this phone; nothing changes on GitHub." +
                       (_github.CanSave(_kind) ? " Linked: you can publish." : " To publish, link it in Library settings.");
        _status.Text = "Loading…";
        _status.Fg(Theme.OnSurfaceVariant);
        try
        {
            var items = await _github.ListAsync(_kind);
            _status.Text = items.Count == 0 ? "The library has nothing here yet. Publish from the list on the previous screen." : $"{items.Count} in the library.";
            foreach (var item in items) _list.Add(Row(item));
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _status.Fg(Theme.Error);
        }
    }

    private View Row(GitHubLibraryService.Item item)
    {
        var local = _kind == "templates"
            ? _templates.List().Any(e => e.Id == item.Name)
            : _conditions.Library.Find(item.Name) is not null;
        var import = Theme.Tonal(local ? "Import again" : "Import", Theme.Icons.Download);
        var detail = Theme.Secondary(local ? "You already have this one; importing again asks whether to replace it or keep both." : "");
        import.Clicked += async (_, _) =>
        {
            import.IsEnabled = false;
            try { detail.Text = await ImportAsync(item); }
            catch (Exception ex) { detail.Text = ex.Message; detail.Fg(Theme.Error); }
            import.IsEnabled = true;
        };
        var g = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
        g.Add(new VerticalStackLayout { Spacing = 2, Children = { Theme.SectionTitle(item.Name), detail } }, 0, 0);
        g.Add(import, 1, 0);
        import.VerticalOptions = LayoutOptions.Center;
        return Theme.Card(g, 12);
    }

    private async Task<string> ImportAsync(GitHubLibraryService.Item item)
    {
        var json = await _github.DownloadAsync(item);
        if (_kind == "conditions")
        {
            var c = ConditionStore.Parse(json);
            if (_conditions.Library.Find(c.Id) is not null)
            {
                var choice = await DisplayActionSheetAsync($"\"{c.DisplayName}\" is already on this phone", "Cancel", null, "Replace mine", "Keep both");
                if (choice == "Keep both") { c.Id = _conditions.Store.UniqueId(c.Id); c.Name += " (shared)"; }
                else if (choice != "Replace mine") return "Not imported.";
            }
            var r = _conditions.Save(c);
            return r.IsValid ? $"Imported \"{c.DisplayName}\"." : "Imported with problems: " + string.Join("; ", r.Errors);
        }

        var schema = SchemaJson.Parse(json);
        var notes = new List<string>();
        // Decide about a template with the same id first, so "Cancel" leaves nothing behind.
        if (_templates.List().Any(e => e.Id == schema.Id))
        {
            var choice = await DisplayActionSheetAsync($"\"{schema.Name}\" is already on this phone", "Cancel", null, "Replace mine", "Keep both");
            if (choice == "Keep both") { schema.Id = _templates.Store.UniqueId(schema.Id); schema.Name += " (shared)"; }
            else if (choice != "Replace mine") return "Not imported.";
        }
        // Conditions it needs that this phone doesn't have: fetch them from the library too.
        var missing = schema.Conditions.Any(r => _conditions.Library.Find(r.Ref) is null);
        var shared = missing && _github.Has("conditions") ? await _github.ListAsync("conditions") : new List<GitHubLibraryService.Item>();
        if (missing && !_github.Has("conditions")) notes.Add("It uses modules this phone doesn't have: choose a modules library in Library settings to import them.");
        foreach (var r in schema.Conditions)
            await ImportMissingConditionAsync(r.Ref, shared, notes, depth: 0);

        var saved = _templates.Save(schema);
        _state.NotifyTemplatesChanged();
        if (!saved.IsValid) notes.Add("Problems: " + string.Join("; ", saved.Errors));
        return $"Imported \"{schema.Name}\"." + (notes.Count > 0 ? " " + string.Join(" ", notes) : "");
    }

    private async Task ImportMissingConditionAsync(string id, List<GitHubLibraryService.Item> shared, List<string> notes, int depth)
    {
        if (depth > 4 || _conditions.Library.Find(id) is not null) return;
        var item = shared.FirstOrDefault(i => i.Name == id);
        if (item is null) { if (shared.Count > 0 || _github.Has("conditions")) notes.Add($"Module \"{id}\" isn't in the modules library; add it before printing."); return; }
        var c = ConditionStore.Parse(await _github.DownloadAsync(item));
        _conditions.Save(c);
        notes.Add($"Also imported the module \"{c.DisplayName}\".");
        foreach (var f in c.Fields.Where(f => f.Condition is not null))
            await ImportMissingConditionAsync(f.Condition!, shared, notes, depth + 1);
    }

    // ------------------------------------------------------------------ publishing (used by the list pages)

    /// <summary>Publishes a template and every condition it uses (unchanged files are skipped).</summary>
    public static async Task PublishTemplateAsync(GitHubLibraryService github, TemplateRepository templates,
                                                  ConditionRepository conditions, string id)
    {
        var uses = SavedRun.UsedConditions(templates.Load(id), conditions.Library).Any();
        if (!await ConfirmPublishAsync(github, uses ? new[] { "templates", "conditions" } : new[] { "templates" })) return;
        var page = Host;
        try
        {
            var schema = templates.Load(id);
            var json = SchemaJson.Serialize(schema);
            var changed = new List<string>();
            foreach (var c in SavedRun.UsedConditions(schema, conditions.Library))
                if (await github.PublishAsync("conditions", c.Id, ConditionStore.Serialize(c), $"Update condition {c.DisplayName}") is not null)
                    changed.Add(c.DisplayName);
            var url = await github.PublishAsync("templates", schema.Id, json, $"Update template {schema.Name}");
            var msg = url is null && changed.Count == 0 ? $"\"{schema.Name}\" is already up to date in the library."
                : $"Published \"{schema.Name}\"" + (changed.Count > 0 ? $" and the modules {string.Join(", ", changed)}." : ".");
            await page.DisplayAlertAsync("Shared library", msg, "OK");
        }
        catch (Exception ex) { await page.DisplayAlertAsync("Couldn't publish", ex.Message, "OK"); }
    }

    public static async Task PublishConditionAsync(GitHubLibraryService github, ConditionRepository conditions, string id)
    {
        if (!await ConfirmPublishAsync(github, "conditions")) return;
        var page = Host;
        try
        {
            var c = conditions.Load(id);
            var changed = new List<string>();
            foreach (var used in c.Fields.Where(f => f.Condition is not null).Select(f => conditions.Library.Find(f.Condition!)).OfType<Condition>())
                if (await github.PublishAsync("conditions", used.Id, ConditionStore.Serialize(used), $"Update condition {used.DisplayName}") is not null)
                    changed.Add(used.DisplayName);
            var url = await github.PublishAsync("conditions", c.Id, ConditionStore.Serialize(c), $"Update condition {c.DisplayName}");
            await page.DisplayAlertAsync("Shared library", url is null && changed.Count == 0 ? $"\"{c.DisplayName}\" is already up to date." : $"Published \"{c.DisplayName}\".", "OK");
        }
        catch (Exception ex) { await page.DisplayAlertAsync("Couldn't publish", ex.Message, "OK"); }
    }

    private static Page Host => Application.Current!.Windows[0].Page!;

    /// <summary>Publishing writes to the library of each kind involved (a template's modules go to the modules library).</summary>
    private static async Task<bool> ConfirmPublishAsync(GitHubLibraryService github, params string[] kinds)
    {
        var page = Host;
        foreach (var kind in kinds)
        {
            // Several linked libraries of this kind: ask which one (it becomes the one in use).
            var linked = github.Libraries.Where(l => l.CanHold(kind) && github.IsLinked(l.FullName)).ToList();
            if (linked.Count > 1 || (linked.Count == 1 && !github.CanSave(kind)))
            {
                var what = kind == "conditions" ? "modules" : "templates";
                var current = github.CanSave(kind) ? github.RepoFor(kind) : null;
                var names = linked.Select(l => l.FullName == current ? l.FullName + "  (in use)" : l.FullName).ToArray();
                var pick = await page.DisplayActionSheetAsync($"Publish to which {what} library?", "Cancel", null, names);
                var at = pick is null ? -1 : Array.IndexOf(names, pick); // the line chosen, "(in use)" or not
                var chosen = at >= 0 ? linked[at] : null;
                if (chosen is null) return false;
                github.UseFor(chosen);
            }
        }
        foreach (var kind in kinds)
            if (!github.CanSave(kind))
            {
                var what = kind == "conditions" ? "modules" : "templates";
                await page.DisplayAlertAsync("Link the library", github.Has(kind)
                    ? $"Publishing needs a link to {github.RepoFor(kind)} (the {what} library). Open Templates → Shared library → Library settings and tap Link next to it (takes a minute, once)."
                    : $"Publishing needs a {what} library. Open Templates → Shared library → Library settings to add and link one.", "OK");
                return false;
            }
        var where = string.Join(" and ", kinds.Select(github.WebUrlFor).Distinct());
        return await page.DisplayAlertAsync("Publish to the shared library?",
            $"This writes to {where}. If a repository is public, anyone can see it.", "Publish", "Cancel");
    }
}
