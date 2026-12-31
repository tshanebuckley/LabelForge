using LabelForge.App.Services;
using LabelForge.Core.Conditions;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>The condition library: reusable conditions that templates refer to by id.</summary>
public sealed class ConditionsPage : TabView
{
    private readonly ConditionRepository _repo;
    private readonly TemplateRepository _templates;
    private readonly VerticalStackLayout _list = new() { Spacing = 12 };

    private readonly DataRepos _data;
    private readonly GitHubLibraryService _github;
    private readonly AppState _state;

    public ConditionsPage(ConditionRepository repo, TemplateRepository templates, GitHubLibraryService github, DataRepos data, AppState state)
    {
        _repo = repo; _templates = templates; _github = github; _state = state; _data = data;
        Title = "Conditions";
        this.Bg(Theme.Background);

        var add = Theme.FilledButton("New condition", Theme.Icons.Add);
        add.Clicked += async (_, _) => await OpenEditorAsync(null);
        var restore = Theme.TextButton("Restore built-ins", Theme.Icons.Restore);
        restore.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Restore built-in conditions?",
                    "Resets the built-in conditions (Antibody stain, Section, Staining panel, Cell line, Organoid type, Organoid age) to their original values. Your other conditions are kept.",
                    "Restore", "Cancel")) return;
            _repo.RestoreBuiltIns(overwrite: true);
        };

        // No page title: the highlighted tab already says where you are.
        var library = Theme.Outlined("Shared library", Theme.Icons.Public);
        library.Clicked += async (_, _) =>
            await Navigation.PushModalAsync(new LibraryPage(_github, _templates, _repo, _data, _state, "conditions"), animated: false);
        var header = Theme.Wrap(add, library, restore);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 16), Spacing = 12, MaximumWidthRequest = 900,
                Children =
                {
                    header,
                    Theme.Secondary("Define each experimental condition once, then use it in any template. A set (e.g. Treatment) " +
                                    "gives every value its own labels; a single condition (e.g. Stain) is one value for the whole batch."),
                    _list,
                },
            },
        };
        _repo.Changed += () => MainThread.BeginInvokeOnMainThread(Refresh);
    }

    public override void OnShown()
    {
        Refresh();
    }

    private Dictionary<string, List<string>> UsageByCondition()
    {
        var usage = new Dictionary<string, List<string>>();
        foreach (var t in _templates.List().Where(t => t.LoadError is null))
        {
            try
            {
                foreach (var r in _templates.Load(t.Id).Conditions)
                {
                    if (!usage.TryGetValue(r.Ref, out var l)) usage[r.Ref] = l = new();
                    l.Add(t.Name);
                }
            }
            catch { /* unreadable template: skip */ }
        }
        return usage;
    }

    private void Refresh()
    {
        _list.Children.Clear();
        var usage = UsageByCondition();
        foreach (var e in _repo.List())
        {
            if (e.LoadError is not null)
            {
                _list.Add(Theme.Card(new VerticalStackLayout
                {
                    Children = { Theme.SectionTitle(e.Name), new Label { Text = "Can't be read: " + e.LoadError }.Fg(Theme.Error) },
                }));
                continue;
            }
            var c = _repo.Load(e.Id);
            var usedBy = usage.TryGetValue(c.Id, out var u) ? u : new List<string>();

            var tags = Theme.Wrap(
                Theme.Tag(c.IsSet ? "Set" : "Single", accent: c.IsSet),
                Theme.Tag(c.HasFields ? $"{c.Fields.Count} fields" : c.Input == ConditionInputs.Dropdown ? (c.AllowCustom ? "Dropdown + custom" : "Dropdown only") : "Free text"),
                Theme.Tag("{" + c.Id + "}"));
            foreach (var t in tags.Children.OfType<View>()) t.Margin = new Thickness(0, 0, 6, 0);

            var options = c.HasFields
                ? "Fields: " + string.Join(", ", c.Fields.Select(f => f.Type == FieldKinds.Items
                    ? $"{f.DisplayLabel} (list of {(_repo.Library.Find(f.Condition ?? "")?.DisplayName ?? f.Condition)})"
                    : f.DisplayLabel))
                : c.Options.Count == 0 ? "No preset values"
                : string.Join(", ", c.Options.Take(6).Select(o => string.IsNullOrEmpty(o.Short) ? o.Value : $"{o.Value} ({o.Short})"))
                  + (c.Options.Count > 6 ? $", +{c.Options.Count - 6} more" : "");

            var edit = Theme.Icon(Theme.Icons.Edit, $"Edit {c.DisplayName}");
            edit.Clicked += async (_, _) => await OpenEditorAsync(c.Id);
            var dup = Theme.Icon(Theme.Icons.Copy, $"Duplicate {c.DisplayName}");
            dup.Clicked += (_, _) =>
            {
                var copy = ConditionStore.Parse(ConditionStore.Serialize(c));
                copy.Name += " (copy)";
                copy.Id = _repo.Store.UniqueId(copy.Name);
                _repo.Save(copy);
            };
            var publish = Theme.Icon(Theme.Icons.CloudUpload, $"Publish {c.DisplayName} to the shared library");
            publish.Clicked += async (_, _) => await LibraryPage.PublishConditionAsync(_github, _repo, c.Id);
            var del = Theme.Icon(Theme.Icons.Delete, $"Delete {c.DisplayName}", danger: true);
            del.Clicked += async (_, _) =>
            {
                var msg = usedBy.Count == 0 ? $"Delete '{c.DisplayName}'?"
                    : $"'{c.DisplayName}' is used by {string.Join(", ", usedBy)}. Those templates will show an error until you restore or recreate it. Delete anyway?";
                if (await DisplayAlertAsync("Delete condition?", msg, "Delete", "Cancel")) _repo.Delete(c.Id);
            };

            // Title on its own line, buttons under it: long names never get squeezed.
            var head = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { Theme.SectionTitle(c.DisplayName), new HorizontalStackLayout { Spacing = 0, Children = { edit, dup, publish, del } } },
            };

            _list.Add(Theme.Card(new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    head, tags,
                    Theme.Body(options, 14),
                    Theme.Secondary(usedBy.Count == 0 ? "Not used by any template yet." : "Used by: " + string.Join(", ", usedBy)),
                },
            }));
        }
    }

    private async Task OpenEditorAsync(string? id)
    {
        var def = id is null
            ? new Condition { Name = "", Kind = ConditionKinds.Set, Input = ConditionInputs.Dropdown, AllowCustom = true }
            : _repo.Load(id);
        await Navigation.PushAsync(new ConditionEditorPage(_repo, _github, def, isNew: id is null));
    }
}
