using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace LabelForge.App.UI;

/// <summary>
/// Shared library screen → Library settings: which library (the kept list of LabelForge libraries, another repository,
/// or a new one made on GitHub), and the GitHub connection for publishing. Connecting uses a token you create and approve on
/// github.com (pre-filled by LabelForge), so the app has no client IDs or OAuth app of its own.
/// </summary>
public sealed class LibrarySettingsView : VerticalStackLayout
{
    private readonly CloudConfig _config;
    private readonly GitHubLibraryService _github;

    /// <summary>Raised when the repository or the connection changes, so the list can reload.</summary>
    public event Action? Changed;

    public LibrarySettingsView(CloudConfig config, GitHubLibraryService github)
    {
        _config = config; _github = github;
        Spacing = 10;
        Build();
    }

    private Label? _listStatus;

    private void Build()
    {
        Children.Clear();
        var card = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Library"),
                Theme.Secondary("A library is a GitHub repository that holds shared templates and conditions, and the label pages QR codes link to. Browsing a public library needs no account; publishing and making libraries need GitHub access."),
            },
        };
        AddLibraries(card);
        AddOther(card);
        AddCreate(card);

        card.Add(Theme.SectionTitle("GitHub connection"));
        if (_github.SignedInAs is { } who)
        {
            var disconnect = Theme.Outlined("Disconnect", Theme.Icons.Logout);
            disconnect.Clicked += async (_, _) => { await _github.SignOutAsync(); Build(); Changed?.Invoke(); };
            var manage = Theme.TextButton("Manage tokens on GitHub", Theme.Icons.OpenInNew);
            manage.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri("https://github.com/settings/personal-access-tokens"));
            card.Add(Theme.Body($"Connected as {who}: you can publish{(_github.HasLibrary ? "" : " once a library is chosen")}."));
            card.Add(Theme.Wrap(disconnect, manage));
        }
        else
        {
            var status = Theme.Secondary("");
            var create = new CheckBox { IsChecked = !_github.HasLibrary, VerticalOptions = LayoutOptions.Center };
            SemanticProperties.SetDescription(create, "Let LabelForge list and make libraries");
            var createRow = new HorizontalStackLayout
            {
                Spacing = 4,
                Children = { create, new Label { Text = "Let LabelForge list and make libraries", VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface) },
            };
            var how = Theme.Body("");
            void Explain() => how.Text = create.IsChecked
                ? "On GitHub (LabelForge fills in the form): under Repository access choose \"All repositories\" (so new libraries are covered). Check the permissions: Contents and Repository creation, both read and write; if Repository creation is missing, tap Add permissions and search for it. Repository creation only lets the token make repositories: it can't change their settings or delete them. Tap Generate token and copy it, then come back and paste it here."
                : "On GitHub (LabelForge fills in the form): under Repository access choose \"Only select repositories\" → your library (or libraries), tap Generate token and copy it. Then come back and paste it here. LabelForge then sees only those libraries and can't make new ones.";
            create.CheckedChanged += (_, _) => Explain();
            Explain();
            var make = Theme.Tonal("1. Make a token on GitHub", Theme.Icons.OpenInNew);
            make.Clicked += async (_, _) =>
            {
                if (!create.IsChecked && !_github.HasLibrary) { Say(status, "Choose or enter a library above first, or tick \"Let LabelForge list and make libraries\".", true); return; }
                await Launcher.Default.OpenAsync(new Uri(_github.NewTokenUrl(create.IsChecked)));
            };
            var token = new Entry { Placeholder = "github_pat_…", IsPassword = true, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
            SemanticProperties.SetDescription(token, "GitHub token");
            var connect = Theme.FilledButton("2. Paste token & connect", Theme.Icons.Paste);
            connect.Clicked += async (_, _) =>
            {
                var value = token.Text;
                if (string.IsNullOrWhiteSpace(value))
                {
                    try { value = await Clipboard.Default.GetTextAsync(); } catch { }
                }
                if (string.IsNullOrWhiteSpace(value)) { Say(status, "Copy the token on GitHub first, then tap this again (or paste it in the box).", true); return; }
                connect.IsEnabled = false;
                Say(status, "Checking the token…");
                try
                {
                    await _github.ConnectAsync(value);
                    try { await Clipboard.Default.SetTextAsync(""); } catch { } // don't leave the token on the clipboard
                    Build();
                    Changed?.Invoke();
                }
                catch (Exception ex)
                {
                    connect.IsEnabled = true;
                    Say(status, ex.Message, true);
                }
            };
            card.Add(createRow);
            card.Add(how);
            card.Add(make);
            card.Add(Theme.Field("Token (or leave empty to paste from the clipboard)", token, "Kept in this phone's secure storage. Revoke it on GitHub any time.", out _));
            card.Add(connect);
            card.Add(status);
        }
        // QR codes that link to a page with the label's details (Print → Adjust layout → What the QR code holds).
        var pages = new CheckBox { IsChecked = _config.PagesLinks, VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetDescription(pages, "Shorter QR links with GitHub Pages");
        pages.CheckedChanged += (_, e) => _config.PagesLinks = e.Value;
        var pagesRow = new HorizontalStackLayout
        {
            Spacing = 4,
            Children = { pages, new Label { Text = "Shorter links with GitHub Pages", VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface) },
        };
        var pagesSetup = Theme.TextButton("Switch on Pages on GitHub", Theme.Icons.OpenInNew);
        pagesSetup.Clicked += async (_, _) =>
        {
            if (_config.LibraryRepo.Contains('/')) await Launcher.Default.OpenAsync(new Uri($"{_github.WebUrl}/settings/pages"));
        };
        card.Add(Theme.SectionTitle("QR code links"));
        card.Add(Theme.Secondary("A QR code can hold a link instead of all the details: when printing, LabelForge saves a page for each label in this repository (l/ → a folder for the day → numbered pages), and any phone camera opens it. Anyone with the link can read a public repository's pages, so keep anything confidential off the label."));
        card.Add(pagesRow);
        card.Add(Theme.Secondary("A shorter address makes a smaller QR code, which leaves more room for text on narrow tape. On GitHub: Settings → Pages → Deploy from a branch → main, / (root) → Save. Pages appear a minute or two after printing."));
        card.Add(pagesSetup);

        Children.Add(Theme.Card(card));
    }

    // ---- the libraries this phone knows, the active one marked; the list is kept and refreshed on request

    private void AddLibraries(VerticalStackLayout card)
    {
        var libs = _github.Libraries;
        if (libs.Count == 0)
            card.Add(Theme.Body("No library chosen yet. Refresh the list after connecting GitHub, make a new library, or enter one below."));
        foreach (var lib in libs)
        {
            var active = lib.FullName.Equals(_config.LibraryRepo, StringComparison.OrdinalIgnoreCase);
            var text = new VerticalStackLayout
            {
                Spacing = 2,
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = lib.FullName, FontSize = 15, FontAttributes = active ? FontAttributes.Bold : FontAttributes.None, LineBreakMode = LineBreakMode.CharacterWrap }.Fg(Theme.OnSurface),
                    Theme.Secondary((lib.Private ? "private" : "public") + (lib.Description.Length > 0 ? " · " + lib.Description : "")),
                },
            };
            View end;
            if (active) end = Theme.Tag("Active", accent: true);
            else
            {
                var use = Theme.Tonal("Use", Theme.Icons.Check);
                use.Clicked += (_, _) => { _github.Use(lib); Build(); Changed?.Invoke(); };
                SemanticProperties.SetDescription(use, $"Use {lib.FullName} as the library");
                end = use;
            }
            var open = Theme.Icon(Theme.Icons.OpenInNew, $"Open {lib.FullName} on GitHub");
            open.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri($"https://github.com/{lib.FullName}"));
            var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 4 };
            row.Add(text, 0, 0);
            row.Add(open, 1, 0);
            row.Add(end, 2, 0);
            card.Add(row);
        }
        _listStatus = Theme.Secondary(_config.LibrariesCheckedAt is { } at
            ? $"List from GitHub, {Ago(at)}. Libraries made in LabelForge carry the topic {LibraryRepos.Topic}; others are found by \"labelforge\" in their name."
            : "This list isn't from GitHub yet.");
        var refresh = Theme.TextButton("Refresh the list from GitHub", Theme.Icons.Refresh);
        refresh.Clicked += async (_, _) =>
        {
            refresh.IsEnabled = false;
            Say(_listStatus, "Looking on GitHub…");
            try { await _github.RefreshLibrariesAsync(); Build(); }
            catch (Exception ex) { refresh.IsEnabled = true; Say(_listStatus, ex.Message, true); }
        };
        card.Add(_listStatus);
        card.Add(refresh);
        // first time connected: look once, then the kept list is used
        if (_config.LibrariesCheckedAt is null && _github.SignedInAs is not null)
            Dispatcher.Dispatch(async () =>
            {
                try { await _github.RefreshLibrariesAsync(); Build(); } catch { /* the button is there */ }
            });
    }

    private void AddOther(VerticalStackLayout card)
    {
        var repo = new Entry { Placeholder = "owner/name", Keyboard = Keyboard.Url, IsSpellCheckEnabled = false };
        var status = Theme.Secondary("");
        var use = Theme.Outlined("Use this repository", Theme.Icons.Check);
        async Task UseTyped()
        {
            if (string.IsNullOrWhiteSpace(repo.Text)) { Say(status, "Enter owner/name, or paste the repository's GitHub address.", true); return; }
            use.IsEnabled = false;
            Say(status, "Looking it up…");
            try { await _github.UseAsync(repo.Text!); Build(); Changed?.Invoke(); }
            catch (Exception ex) { use.IsEnabled = true; Say(status, ex.Message, true); }
        }
        use.Clicked += async (_, _) => await UseTyped();
        repo.Completed += async (_, _) => await UseTyped();
        card.Add(Theme.Field("Another repository", repo, "owner/name or its GitHub address, e.g. a library someone shared with you.", out _));
        card.Add(use);
        card.Add(status);
    }

    private void AddCreate(VerticalStackLayout card)
    {
        card.Add(Theme.SectionTitle("New library"));
        if (_github.SignedInAs is not { } who)
        {
            card.Add(Theme.Secondary("Connect GitHub below (with \"Let LabelForge list and make libraries\" ticked) to make a new library from here."));
            return;
        }
        var taken = _github.Libraries.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suggested = LibraryRepos.SuggestedName;
        for (var i = 2; taken.Contains(suggested); i++) suggested = $"{LibraryRepos.SuggestedName}-{i}";
        var name = new Entry { Text = suggested, Keyboard = Keyboard.Url, IsSpellCheckEnabled = false };
        var priv = new CheckBox { IsChecked = false, VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetDescription(priv, "Private repository");
        var privRow = new HorizontalStackLayout
        {
            Spacing = 4,
            Children = { priv, new Label { Text = "Private (scanned links then open only for people with access)", VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface) },
        };
        var status = Theme.Secondary("");
        var create = Theme.FilledButton("Make the library on GitHub", Theme.Icons.Add);
        create.Clicked += async (_, _) =>
        {
            if (LibraryRepos.NameProblem(name.Text) is { } problem) { Say(status, problem, true); return; }
            create.IsEnabled = false;
            Say(status, "Making it on GitHub…");
            try
            {
                await _github.CreateLibraryAsync(name.Text!, priv.IsChecked);
                Build();
                Changed?.Invoke();
            }
            catch (Exception ex) { create.IsEnabled = true; Say(status, ex.Message, true); }
        };
        card.Add(Theme.Field("Name", name, $"Made on {who}'s account and used as the library straight away.", out _));
        card.Add(privRow);
        card.Add(create);
        card.Add(status);
    }

    private static string Ago(DateTimeOffset at)
    {
        var d = DateTimeOffset.Now - at;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago" : at.ToLocalTime().ToString("d MMM yyyy");
    }

    private static void Say(Label label, string text, bool error = false)
    {
        label.Text = text;
        label.Fg(error ? Theme.Error : Theme.OnSurfaceVariant);
    }
}
