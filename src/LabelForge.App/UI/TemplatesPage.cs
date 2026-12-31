using Microsoft.Maui.ApplicationModel.DataTransfer;
using LabelForge.App.Services;
using LabelForge.Core.Schema;
using LabelForge.Core.Conditions;

namespace LabelForge.App.UI;

/// <summary>List, open, edit, duplicate, import, export and delete saved templates.</summary>
public sealed class TemplatesPage : TabView
{
    private readonly TemplateRepository _repo;
    private readonly AppState _state;
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };

    private readonly ConditionRepository _conditions;

    private readonly DataRepos _data;
    private readonly GitHubLibraryService _github;

    public TemplatesPage(TemplateRepository repo, AppState state, ConditionRepository conditions, GitHubLibraryService github, DataRepos data)
    {
        _repo = repo; _state = state; _conditions = conditions; _github = github; _data = data;
        Title = "Templates";
        this.Bg(Theme.Background);

        var newButton = Theme.FilledButton("New template", Theme.Icons.Add);
        newButton.Clicked += async (_, _) => await OpenEditorAsync(null, BlankTemplateJson());
        var pasteButton = Theme.Outlined("Paste JSON", Theme.Icons.Paste);
        pasteButton.Clicked += async (_, _) => await ImportFromClipboardAsync();
        var fileButton = Theme.Outlined("Import file", Theme.Icons.Upload);
        fileButton.Clicked += async (_, _) => await ImportFromFileAsync();
        var restoreButton = Theme.TextButton("Restore built-in", Theme.Icons.Restore);
        restoreButton.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Restore built-in templates?", "This resets the built-in Organoid slide template to its original. Your own templates are kept.", "Restore", "Cancel")) return;
            _repo.RestoreBuiltIns(overwrite: true);
            Changed();
        };

        var libraryButton = Theme.Outlined("Shared library", Theme.Icons.Public);
        libraryButton.Clicked += async (_, _) =>
            await Navigation.PushModalAsync(new LibraryPage(_github, _repo, _conditions, _data, _state, "templates"), animated: false);
        var toolbar = Theme.Wrap(newButton, libraryButton, pasteButton, fileButton, restoreButton);
        foreach (var c in toolbar.Children.OfType<View>()) c.Margin = new Thickness(0, 0, 8, 8);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20 + Theme.ScrollGutter, 16), Spacing = 12, MaximumWidthRequest = 900,
                Children =
                {
                    Theme.Secondary("A template is a label layout: its size, text lines, numbering and which conditions it uses."),
                    toolbar,
                    _list,
                    Theme.Secondary($"Saved in {_repo.Store.Directory}", 11),
                },
            },
        };
        _state.TemplatesChanged += () => MainThread.BeginInvokeOnMainThread(Refresh);
    }

    public override void OnShown()
    {
        Refresh();
    }

    private void Changed()
    {
        Refresh();
        _state.NotifyTemplatesChanged();
    }

    private void Refresh()
    {
        _list.Children.Clear();
        var library = _conditions.Library;
        foreach (var e in _repo.List())
        {
            string details;
            if (e.LoadError is not null) details = "Can't be read: " + e.LoadError;
            else
            {
                try
                {
                    var t = _repo.Load(e.Id);
                    var conds = t.Conditions.Select(r => (library.Find(r.Ref)?.DisplayName ?? r.Ref + " (missing)") + (r.Optional ? " (optional)" : ""));
                    details = $"{t.Label.TapeWidthMm:0.##} mm tape · " +
                              (t.Conditions.Count == 0 ? "no conditions" : "conditions: " + string.Join(", ", conds));
                }
                catch (Exception ex) { details = ex.Message; }
            }

            var use = Theme.Tonal("Use", Theme.Icons.Print);
            use.IsEnabled = e.LoadError is null;
            use.Clicked += (_, _) =>
            {
                _state.SelectTemplate(e.Id);
                RootPage.Current?.ShowTab(0);
            };
            var edit = Theme.Icon(Theme.Icons.Edit, $"Edit {e.Name}");
            edit.Clicked += async (_, _) => await OpenEditorAsync(e.Id, File.ReadAllText(e.Path));
            var dup = Theme.Icon(Theme.Icons.Copy, $"Duplicate {e.Name}");
            dup.IsEnabled = e.LoadError is null;
            dup.Clicked += (_, _) => Duplicate(e.Id);
            // Less-used ways to send a template out, in one menu (keeps the row to four buttons on a phone).
            var more = Theme.Icon(Theme.Icons.More, $"More for {e.Name}: copy, share, publish");
            more.Clicked += async (_, _) =>
            {
                const string copyJson = "Copy as JSON", shareFile = "Share as a file", publishIt = "Publish to the shared library";
                var options = e.LoadError is null ? new[] { copyJson, shareFile, publishIt } : new[] { copyJson, shareFile };
                switch (await DisplayActionSheetAsync(e.Name, "Cancel", null, options))
                {
                    case copyJson:
                        await Clipboard.SetTextAsync(File.ReadAllText(e.Path));
                        await DisplayAlertAsync("Copied", $"'{e.Name}' is on the clipboard as JSON.", "OK");
                        break;
                    case shareFile:
                        await Share.RequestAsync(new ShareFileRequest { Title = e.Name, File = new ShareFile(e.Path, "application/json") });
                        break;
                    case publishIt:
                        await LibraryPage.PublishTemplateAsync(_github, _repo, _conditions, e.Id);
                        break;
                }
            };
            var del = Theme.Icon(Theme.Icons.Delete, $"Delete {e.Name}", danger: true);
            del.Clicked += async (_, _) =>
            {
                if (!await DisplayAlertAsync("Delete template?", $"Delete '{e.Name}'? This can't be undone.", "Delete", "Cancel")) return;
                _repo.Delete(e.Id);
                Changed();
            };

            var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
            head.Add(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    Theme.SectionTitle(e.Name),
                    e.LoadError is null ? Theme.Secondary(details) : new Label { Text = details, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.Error),
                },
            }, 0, 0);
            head.Add(use, 1, 0);
            use.VerticalOptions = LayoutOptions.Start;

            _list.Add(Theme.Card(new VerticalStackLayout
            {
                Spacing = 4,
                Children = { head, new HorizontalStackLayout { Spacing = 0, Children = { edit, dup, more, del } } },
            }));
        }
    }

    private void Duplicate(string id)
    {
        var s = _repo.Load(id);
        s.Id = _repo.Store.UniqueId(s.Id);
        s.Name += " (copy)";
        _repo.Save(s);
        Changed();
    }

    private async Task OpenEditorAsync(string? originalId, string json)
    {
        var page = new TemplateEditorPage(_repo, _conditions, _github, originalId, json);
        page.Saved += id => { Changed(); _state.SelectTemplate(id); };
        await Navigation.PushAsync(page);
    }

    private async Task ImportFromClipboardAsync()
    {
        var text = await Clipboard.GetTextAsync();
        if (string.IsNullOrWhiteSpace(text)) { await DisplayAlertAsync("Clipboard is empty", "Copy a template's JSON first.", "OK"); return; }
        await OpenEditorAsync(null, text);
    }

    private async Task ImportFromFileAsync()
    {
        try
        {
            var file = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "Choose a template (.json)",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.Android] = new[] { "application/json", "text/plain", "application/octet-stream" },
                }),
            });
            if (file is null) return;
            using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            await OpenEditorAsync(null, await reader.ReadToEndAsync());
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Import failed", ex.Message, "OK");
        }
    }

    private static string BlankTemplateJson() => """
        {
          "schemaVersion": 1,
          "id": "my-template",
          "name": "My template",
          "description": "",
          "label": { "tapeWidthMm": 19.05, "lengthMode": "auto", "minLengthMm": 10, "maxLengthMm": 25, "maxFontMm": 3.0, "cutGuides": "ticks", "cutBetween": "none" },
          "conditions": [
            { "ref": "cell_line" },
            { "ref": "organoid_age", "optional": true }
          ],
          "fields": [
            { "key": "count", "type": "integer", "label": "Labels", "default": 1, "min": 1, "max": 50 },
            { "key": "start", "type": "integer", "label": "First number", "default": 1, "format": "000" }
          ],
          "repeat": {
            "axes": [ { "name": "k", "from": 1, "to": "count" } ],
            "counter": { "name": "n", "start": "start" }
          },
          "lines": [
            { "text": "#{n} {today:yyMMdd}", "size": 1.1, "bold": true },
            { "text": "{cell_line} {organoid_age}", "size": 1.0 }
          ]
        }
        """;


}
