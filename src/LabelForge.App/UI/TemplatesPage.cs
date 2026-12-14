using Microsoft.Maui.ApplicationModel.DataTransfer;
using LabelForge.App.Services;
using LabelForge.Core.Schema;

namespace LabelForge.App.UI;

/// <summary>List, open, edit, duplicate, import, export and delete saved templates.</summary>
public sealed class TemplatesPage : ContentPage
{
    private readonly TemplateRepository _repo;
    private readonly AppState _state;
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };

    public TemplatesPage(TemplateRepository repo, AppState state)
    {
        _repo = repo; _state = state;
        Title = "Templates";

        var newButton = new Button { Text = "New from blank" };
        newButton.Clicked += async (_, _) => await OpenEditorAsync(null, BlankTemplateJson());
        var pasteButton = new Button { Text = "Import from clipboard" };
        pasteButton.Clicked += async (_, _) => await ImportFromClipboardAsync();
        var fileButton = new Button { Text = "Import file…" };
        fileButton.Clicked += async (_, _) => await ImportFromFileAsync();
        var restoreButton = new Button { Text = "Restore built-ins" };
        restoreButton.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Restore built-in templates?", "This overwrites the built-in templates (slide, 1.5 ml tube, calibration) with the originals. Your own templates are kept.", "Restore", "Cancel")) return;
            _repo.RestoreBuiltIns(overwrite: true);
            Changed();
        };

        var toolbar = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { newButton, pasteButton, fileButton, restoreButton } };
        foreach (var c in toolbar.Children.OfType<View>()) c.Margin = new Thickness(0, 0, 8, 6);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 12, Spacing = 8,
                Children =
                {
                    toolbar,
                    new Label { Text = $"Saved in {_repo.Store.Directory}", FontSize = 11, TextColor = Colors.Gray },
                    _list,
                },
            },
        };
        _state.TemplatesChanged += () => MainThread.BeginInvokeOnMainThread(Refresh);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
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
        foreach (var e in _repo.List())
        {
            var use = new Button { Text = "Use", IsEnabled = e.LoadError is null };
            use.Clicked += (_, _) =>
            {
                _state.SelectTemplate(e.Id);
                (Shell.Current as AppShell)?.ShowPrintTab();
            };
            var edit = new Button { Text = "Edit" };
            edit.Clicked += async (_, _) => await OpenEditorAsync(e.Id, File.ReadAllText(e.Path));
            var dup = new Button { Text = "Duplicate", IsEnabled = e.LoadError is null };
            dup.Clicked += (_, _) => Duplicate(e.Id);
            var copy = new Button { Text = "Copy JSON" };
            copy.Clicked += async (_, _) =>
            {
                await Clipboard.SetTextAsync(File.ReadAllText(e.Path));
                await DisplayAlert("Copied", $"'{e.Name}' is on the clipboard as JSON.", "OK");
            };
            var share = new Button { Text = "Share file" };
            share.Clicked += async (_, _) => await Share.RequestAsync(new ShareFileRequest { Title = e.Name, File = new ShareFile(e.Path, "application/json") });
            var del = new Button { Text = "Delete", TextColor = Colors.Firebrick };
            del.Clicked += async (_, _) =>
            {
                if (!await DisplayAlert("Delete template?", $"Delete '{e.Name}'? This can't be undone.", "Delete", "Cancel")) return;
                _repo.Delete(e.Id);
                Changed();
            };

            var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { use, edit, dup, copy, share, del } };
            foreach (var b in buttons.Children.OfType<View>()) b.Margin = new Thickness(0, 4, 6, 0);

            _list.Add(new Border
            {
                Padding = 10,
                Stroke = Colors.LightGray,
                Content = new VerticalStackLayout
                {
                    Spacing = 2,
                    Children =
                    {
                        new Label { Text = e.Name, FontAttributes = FontAttributes.Bold, FontSize = 16 },
                        new Label { Text = e.LoadError is null ? (e.Description ?? e.Id) : "Can't be read: " + e.LoadError,
                                    FontSize = 12, TextColor = e.LoadError is null ? Colors.Gray : Colors.Firebrick },
                        buttons,
                    },
                },
            });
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
        var page = new TemplateEditorPage(_repo, originalId, json);
        page.Saved += id => { Changed(); _state.SelectTemplate(id); };
        await Navigation.PushAsync(page);
    }

    private async Task ImportFromClipboardAsync()
    {
        var text = await Clipboard.GetTextAsync();
        if (string.IsNullOrWhiteSpace(text)) { await DisplayAlert("Clipboard is empty", "Copy a template's JSON first.", "OK"); return; }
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
            await DisplayAlert("Import failed", ex.Message, "OK");
        }
    }

    private static string BlankTemplateJson() => """
        {
          "schemaVersion": 1,
          "id": "my-template",
          "name": "My template",
          "description": "",
          "label": { "tapeWidthMm": 12.7, "lengthMode": "auto", "minLengthMm": 8, "maxLengthMm": 30, "maxFontMm": 3.0, "cutGuides": "ticks", "cutBetween": "none" },
          "fields": [
            { "key": "items", "type": "list", "label": "Items (one per line)", "default": ["A", "B"], "required": true },
            { "key": "count", "type": "integer", "label": "Copies of each", "default": 2, "min": 1, "max": 50 },
            { "key": "start", "type": "integer", "label": "First number", "default": 1, "format": "00" }
          ],
          "repeat": {
            "axes": [ { "name": "item", "field": "items" }, { "name": "k", "from": 1, "to": "count" } ],
            "counter": { "name": "n", "start": "start" }
          },
          "lines": [
            { "text": "{item} #{n}", "size": 1.2, "bold": true },
            { "text": "{today:yyMMdd} {k}/{count}", "size": 0.9 }
          ]
        }
        """;
}
