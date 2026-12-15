using LabelForge.App.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace LabelForge.App.UI;

/// <summary>
/// Shared library screen → Library settings: which repository, and the GitHub connection for publishing. Connecting uses a token you create and approve on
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

    private void Build()
    {
        Children.Clear();
        var repo = new Entry { Text = _config.LibraryRepo, Placeholder = "owner/labelforge-library", Keyboard = Keyboard.Url, IsSpellCheckEnabled = false };
        void SaveRepo()
        {
            var before = _config.LibraryRepo;
            _config.LibraryRepo = repo.Text ?? "";
            if (before != _config.LibraryRepo) Changed?.Invoke();
        }
        repo.Unfocused += (_, _) => SaveRepo();
        repo.Completed += (_, _) => SaveRepo();
        SemanticProperties.SetDescription(repo, "Shared library repository (owner/name)");
        var openRepo = Theme.TextButton("Open on GitHub", Theme.Icons.OpenInNew);
        openRepo.Clicked += async (_, _) =>
        {
            SaveRepo();
            if (_config.LibraryRepo.Contains('/')) await Launcher.Default.OpenAsync(new Uri(_github.WebUrl));
        };

        var card = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Library settings"),
                Theme.Secondary("The GitHub repository that holds the shared templates and conditions. Browsing a public library needs no account; publishing needs GitHub access to it."),
                Theme.Field("Library repository", repo, "owner/name, or paste its GitHub address", out _),
                openRepo,
            },
        };

        if (_github.SignedInAs is { } who)
        {
            var disconnect = Theme.Outlined("Disconnect", Theme.Icons.Logout);
            disconnect.Clicked += async (_, _) => { await _github.SignOutAsync(); Build(); Changed?.Invoke(); };
            var manage = Theme.TextButton("Manage tokens on GitHub", Theme.Icons.OpenInNew);
            manage.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri("https://github.com/settings/personal-access-tokens"));
            card.Add(Theme.Body($"Connected as {who}: you can publish."));
            card.Add(Theme.Wrap(disconnect, manage));
        }
        else
        {
            var status = Theme.Secondary("");
            var make = Theme.Tonal("1. Make a token on GitHub", Theme.Icons.OpenInNew);
            make.Clicked += async (_, _) =>
            {
                SaveRepo();
                if (!_config.LibraryRepo.Contains('/')) { Say(status, "Enter the library repository first (owner/name).", true); return; }
                await Launcher.Default.OpenAsync(new Uri(_github.NewTokenUrl));
            };
            var token = new Entry { Placeholder = "github_pat_…", IsPassword = true, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
            SemanticProperties.SetDescription(token, "GitHub token");
            var connect = Theme.FilledButton("2. Paste token & connect", Theme.Icons.Paste);
            connect.Clicked += async (_, _) =>
            {
                SaveRepo();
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
            card.Add(Theme.Body("To publish: make a token on GitHub (LabelForge fills in the form), choose \"Only select repositories\" → your library, tap Generate token and copy it. Then come back and paste it here."));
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
            SaveRepo();
            if (_config.LibraryRepo.Contains('/')) await Launcher.Default.OpenAsync(new Uri($"{_github.WebUrl}/settings/pages"));
        };
        card.Add(Theme.SectionTitle("QR code links"));
        card.Add(Theme.Secondary("A QR code can hold a link instead of all the details: when printing, LabelForge saves a page for each label in this repository (l/ → a folder for the day → numbered pages), and any phone camera opens it. Anyone with the link can read a public repository's pages, so keep anything confidential off the label."));
        card.Add(pagesRow);
        card.Add(Theme.Secondary("A shorter address makes a smaller QR code, which leaves more room for text on narrow tape. On GitHub: Settings → Pages → Deploy from a branch → main, / (root) → Save. Pages appear a minute or two after printing."));
        card.Add(pagesSetup);

        Children.Add(Theme.Card(card));
    }

    private static void Say(Label label, string text, bool error = false)
    {
        label.Text = text;
        label.Fg(error ? Theme.Error : Theme.OnSurfaceVariant);
    }
}
