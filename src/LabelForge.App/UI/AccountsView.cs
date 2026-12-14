using LabelForge.App.Services;

namespace LabelForge.App.UI;

/// <summary>Printer tab → Accounts & sharing: Google Drive (saved runs) and the GitHub shared library.</summary>
public sealed class AccountsView : VerticalStackLayout
{
    private readonly CloudConfig _config;
    private readonly GoogleDriveService _drive;
    private readonly GitHubLibraryService _github;

    public AccountsView(CloudConfig config, GoogleDriveService drive, GitHubLibraryService github)
    {
        _config = config; _drive = drive; _github = github;
        Spacing = 10;
        Build();
    }

    private void Build()
    {
        Children.Clear();

        // ---- Google Drive
        var driveStatus = Theme.Body(_drive.SignedInAs is { } who ? $"Signed in as {who}" : "Not signed in");
        var driveButton = _drive.IsSignedIn ? Theme.Outlined("Sign out", Theme.Icons.Logout) : Theme.Tonal("Sign in to Google Drive", Theme.Icons.Login);
        driveButton.Clicked += async (_, _) =>
        {
            if (_drive.IsSignedIn) await _drive.SignOutAsync();
            else await DeviceSignInPage.RunAsync(Navigation, "Google Drive", _drive.StartSignInAsync, _drive.FinishSignInAsync);
            Build();
        };
        Children.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Google Drive"),
                Theme.Secondary("Saved runs are copied to a \"LabelForge runs\" folder in your Drive, so you can open them on another device. LabelForge can only see the files it creates there."),
                driveStatus,
                driveButton,
            },
        }));

        // ---- GitHub library
        var repo = new Entry { Text = _config.LibraryRepo, Placeholder = "owner/labelforge-library", Keyboard = Keyboard.Url };
        repo.Unfocused += (_, _) => _config.LibraryRepo = repo.Text ?? "";
        repo.Completed += (_, _) => _config.LibraryRepo = repo.Text ?? "";
        SemanticProperties.SetDescription(repo, "Shared library repository (owner/name)");
        var ghStatus = Theme.Body(_github.SignedInAs is { } u ? $"Signed in as {u} (can publish)" : "Not signed in (browse and import only)");
        var ghButton = _github.SignedInAs is not null ? Theme.Outlined("Sign out", Theme.Icons.Logout) : Theme.Tonal("Sign in to GitHub", Theme.Icons.Login);
        ghButton.Clicked += async (_, _) =>
        {
            if (_github.SignedInAs is not null) await _github.SignOutAsync();
            else await DeviceSignInPage.RunAsync(Navigation, "GitHub", _github.StartSignInAsync, _github.FinishSignInAsync);
            Build();
        };
        var openRepo = Theme.TextButton("Open on GitHub", Theme.Icons.OpenInNew);
        openRepo.Clicked += async (_, _) =>
        {
            _config.LibraryRepo = repo.Text ?? "";
            if (_config.LibraryRepo.Contains('/')) await Launcher.Default.OpenAsync(new Uri(_github.WebUrl));
        };
        Children.Add(Theme.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Theme.SectionTitle("Shared library (GitHub)"),
                Theme.Secondary("Templates and conditions that anyone can import. Browse it from the Templates and Conditions tabs; publishing needs a GitHub account that can write to the repository."),
                Theme.Field("Library repository", repo, "owner/name, e.g. your-lab/labelforge-library", out _),
                ghStatus,
                Theme.Wrap(ghButton, openRepo),
            },
        }));

        // ---- Advanced: client IDs (only needed when this build doesn't have them built in)
        var advanced = new VerticalStackLayout { Spacing = 8, IsVisible = false };
        var toggle = Theme.TextButton("Advanced: sign-in client IDs", Theme.Icons.Tune);
        toggle.Clicked += (_, _) => advanced.IsVisible = !advanced.IsVisible;
        Entry Setting(string value, Action<string> set, bool secret = false)
        {
            var e = new Entry { Text = value, IsPassword = secret, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
            e.Unfocused += (_, _) => set(e.Text ?? "");
            return e;
        }
        advanced.Add(Theme.Secondary(
            (_config.HasBuiltInGitHub && _config.HasBuiltInGoogle ? "This build has its client IDs built in; you only need these to use your own. " : "") +
            "See README → Accounts for how to make them. Leave a box empty to use the built-in one."));
        advanced.Add(Theme.Field("GitHub OAuth app client ID", Setting(Preferences.Get("cloud.GitHubClientId", ""), v => _config.GitHubClientId = v), null, out _));
        advanced.Add(Theme.Field("Google client ID (TV and limited input)", Setting(Preferences.Get("cloud.GoogleClientId", ""), v => _config.GoogleClientId = v), null, out _));
        advanced.Add(Theme.Field("Google client secret", Setting(Preferences.Get("cloud.GoogleClientSecret", ""), v => _config.GoogleClientSecret = v, secret: true), null, out _));
        Children.Add(toggle);
        Children.Add(advanced);
    }
}
