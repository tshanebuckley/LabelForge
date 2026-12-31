using LabelForge.App.Services;
using LabelForge.Core.Jobs;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using LabDomain;

namespace LabelForge.App.UI;

/// <summary>
/// Shared library screen → Library settings, the GitHub setup:
/// 1. Connect to GitHub — one account token (all repositories, Metadata read, Repository creation) that lists the
///    LabelForge libraries and makes new ones; it can't read or change files.
/// 2. Your libraries — the kept list; each is linked with its own token (only that repository, Contents read and
///    write), which is what publishing and label pages use.
/// 3. Add a library — make a new repository on GitHub, or add one by name (e.g. shared with you).
/// 4. Data repositories — the ones labtrack pushes graphs and samples to. LabelForge only reads them, to look up the
///    code on a label (SL-A0004) and print it again with what is recorded now.
/// Which library label pages go to is chosen with the QR code (Print → On the label → QR code → a link).
/// Tokens are made and approved on github.com (LabelForge fills in the form): no OAuth app or client IDs.
/// </summary>
public sealed class LibrarySettingsView : VerticalStackLayout
{
    private readonly CloudConfig _config;
    private readonly GitHubLibraryService _github;
    private readonly DataRepos _data;
    private string? _linking;   // the library whose link panel is open (linking, or a new token for a linked one)
    private bool _renewAccount; // the new account token form is open
    private string? _editing;   // the library whose "what it holds" panel is open
    private string? _note;      // a note after linking (e.g. the flag file was added)
    private bool _looked;        // looked on GitHub once on this screen (first time)

    /// <summary>Raised when the libraries, links or the connection change, so the list can reload.</summary>
    public event Action? Changed;

    public LibrarySettingsView(CloudConfig config, GitHubLibraryService github, DataRepos data)
    {
        _config = config; _github = github; _data = data;
        Spacing = 10;
        Build();
    }

    private void Build()
    {
        Children.Clear();
        var card = new VerticalStackLayout { Spacing = 8 };
        if (_note is { } note) { card.Add(Theme.Body(note)); _note = null; }
        AddAccount(card);
        AddLibraries(card);
        AddNew(card);
        AddData(card);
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
            if (_github.HasStore) await Launcher.Default.OpenAsync(new Uri($"{_github.WebUrlFor(LibraryFlag.Labels)}/settings/pages"));
        };
        card.Add(Theme.SectionTitle("QR code links"));
        card.Add(Theme.Secondary("A QR code can hold a link instead of all the details: when printing, LabelForge saves a page for each label in the label store (l/ → a folder for the day → numbered pages), and any phone camera opens it. Anyone with the link can read a public repository's pages, so keep anything confidential off the label."));
        card.Add(pagesRow);
        card.Add(Theme.Secondary("A shorter address makes a smaller QR code, which leaves more room for text on narrow tape. On GitHub: Settings → Pages → Deploy from a branch → main, / (root) → Save. Pages appear a minute or two after printing."));
        card.Add(pagesSetup);

        Children.Add(Theme.Card(card));
    }

    private void Rebuild() { Build(); Changed?.Invoke(); }

    // ---- 1. the account: list and make libraries

    private void AddAccount(VerticalStackLayout card)
    {
        card.Add(Theme.SectionTitle("1. Connect to GitHub"));
        if (_github.AccountUser is { } who)
        {
            card.Add(Theme.Body($"Connected as {who}: LabelForge can list your libraries and make new ones."));
            if (ExpiryText(_github.AccountExpires) is { } when) card.Add(ExpiryLabel(_github.AccountExpires, "The account token " + when));
            var renew = Theme.TextButton("New token", Theme.Icons.Refresh);
            SemanticProperties.SetDescription(renew, "Make a new account token");
            renew.Clicked += (_, _) => { _renewAccount = !_renewAccount; Build(); };
            var disconnect = Theme.Outlined("Disconnect", Theme.Icons.Logout);
            disconnect.Clicked += async (_, _) => { await _github.DisconnectAccountAsync(); Rebuild(); };
            card.Add(Theme.Wrap(renew, disconnect, ManageTokens()));
            if (!_renewAccount) return;
            card.Add(Indented(AccountTokenForm("Paste & replace", "The current token stays in use until the new one checks out. Afterwards, revoke the old one on GitHub (Manage tokens).")));
            return;
        }
        card.Add(Theme.Secondary("One token for your account lists the LabelForge libraries you can see and makes new ones. It can't read or change any files: each library gets its own link (step 2). Browsing a public library needs neither."));
        card.Add(AccountTokenForm("Paste & connect", null));
    }

    /// <summary>Making and pasting the account token: connecting, or replacing the token in use.</summary>
    private View AccountTokenForm(string button, string? note)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        if (note is not null) stack.Add(Theme.Secondary(note));
        stack.Add(Theme.Body("On GitHub (LabelForge fills in the form): under Repository access choose \"All repositories\". Check the permissions: Metadata (read) and Repository creation (read and write); if Repository creation is missing, tap Add permissions and search for it. Tap Generate token, copy it, and come back."));
        var make = Theme.Tonal("Make the account token on GitHub", Theme.Icons.OpenInNew);
        make.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri(_github.AccountTokenUrl));
        stack.Add(make);
        stack.Add(TokenEntry(button, async token =>
        {
            var renewing = _github.AccountUser is not null;
            await _github.ConnectAccountAsync(token);
            if (renewing) _note = "The new account token is in use. Revoke the old one on GitHub (Manage tokens) when you like.";
            _renewAccount = false;
            Rebuild();
        }));
        return stack;
    }

    // ---- 2. the libraries this phone knows, each with its link

    private void AddLibraries(VerticalStackLayout card)
    {
        card.Add(Theme.SectionTitle("2. Your libraries"));
        var libs = _github.Libraries;
        if (libs.Count == 0)
            card.Add(Theme.Body("None yet: connect to GitHub and refresh, make a new library, or add one by name (step 3)."));
        foreach (var lib in libs) card.Add(Row(lib));

        var status = Theme.Secondary(_config.LibrariesCheckedAt is { } at
            ? $"List from GitHub, {Ago(at)}. A repository counts as a library with the topic {LibraryRepos.Topic}, a description starting \"{LibraryRepos.DescriptionStart}\" (libraries made here), or \"labelforge\" in its name."
            : "This list isn't from GitHub yet.");
        var refresh = Theme.TextButton("Refresh the list from GitHub", Theme.Icons.Refresh);
        refresh.Clicked += async (_, _) =>
        {
            refresh.IsEnabled = false;
            Say(status, "Looking on GitHub…");
            try { await _github.RefreshLibrariesAsync(); Rebuild(); }
            catch (Exception ex) { refresh.IsEnabled = true; Say(status, ex.Message, true); }
        };
        card.Add(status);
        card.Add(refresh);
        card.Add(Theme.Secondary($"Each library holds one kind: templates, modules or label pages. Its {LibraryFlag.FileName} file (added when it's linked) says which. Templates and modules come from the libraries in use here; the label store is chosen with the QR code: Print → On the label → QR code → \"A link to a web page\"."));
        // first time with the account connected: look once; afterwards the kept list is used
        if (!_looked && _config.LibrariesCheckedAt is null && _github.AccountUser is not null)
        {
            _looked = true;
            Dispatcher.Dispatch(async () => { try { await _github.RefreshLibrariesAsync(); Rebuild(); } catch { /* the button is there */ } });
        }
    }

    private View Row(LibraryRepo lib)
    {
        var chosenFor = LibraryFlag.AllKinds.Where(k => lib.FullName.Equals(_github.RepoFor(k), StringComparison.OrdinalIgnoreCase) && _github.Has(k)).ToList();
        var linked = _github.IsLinked(lib.FullName);
        var text = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = lib.FullName, FontSize = 15, FontAttributes = chosenFor.Count > 0 ? FontAttributes.Bold : FontAttributes.None, LineBreakMode = LineBreakMode.CharacterWrap }.Fg(Theme.OnSurface),
                Theme.Secondary(string.Join(" · ", new[]
                {
                    lib.Private ? "private" : "public",
                    lib.IsMarked ? LibraryFlag.Describe(lib.Holds) : (linked ? "choose what it holds" : $"not marked yet: link it to choose what it holds"),
                    chosenFor.Count > 0 ? "in use" + (lib.IsMarked ? "" : " for " + string.Join(", ", chosenFor.Select(LibraryFlag.Describe))) : null,
                    linked ? "linked" : "not linked: browse and import only",
                }.Where(x => x is not null))),
            },
        };
        if (linked && ExpiryText(_github.LinkExpires(lib.FullName)) is { } when)
            text.Add(ExpiryLabel(_github.LinkExpires(lib.FullName), "Its token " + when));
        var open = Theme.Icon(Theme.Icons.OpenInNew, $"Open {lib.FullName} on GitHub");
        open.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri($"https://github.com/{lib.FullName}"));
        var buttons = new List<View>();
        // Templates and modules libraries are chosen here; the label store with the QR code (Print screen).
        if (lib.Holds is LibraryFlag.Templates or LibraryFlag.Conditions && !chosenFor.Contains(lib.Holds))
        {
            var use = Theme.TextButton(lib.Holds == LibraryFlag.Templates ? "Use for templates" : "Use for modules", Theme.Icons.Check);
            use.Clicked += (_, _) => { _github.UseFor(lib); Rebuild(); };
            buttons.Add(use);
        }
        if (linked)
        {
            var holds = Theme.TextButton("What it holds", Theme.Icons.Tune);
            holds.Clicked += (_, _) => { _editing = _editing == lib.FullName ? null : lib.FullName; Build(); };
            var unlink = Theme.TextButton("Unlink", Theme.Icons.LinkOff);
            unlink.Clicked += async (_, _) =>
            {
                if (Window?.Page is { } page && !await page.DisplayAlertAsync($"Unlink {lib.FullName}?",
                        "LabelForge forgets this library's token, so it can't save there until it's linked again. Revoke the token on GitHub too if you no longer need it.", "Unlink", "Cancel"))
                    return;
                await _github.UnlinkAsync(lib.FullName);
                Rebuild();
            };
            var renew = Theme.TextButton("New token", Theme.Icons.Refresh);
            SemanticProperties.SetDescription(renew, $"Make a new token for {lib.FullName}");
            renew.Clicked += (_, _) => { _linking = _linking == lib.FullName ? null : lib.FullName; Build(); };
            buttons.Add(holds);
            buttons.Add(renew);
            buttons.Add(unlink);
        }
        else
        {
            var link = Theme.Tonal("Link", Theme.Icons.Link);
            link.Clicked += (_, _) => { _linking = _linking == lib.FullName ? null : lib.FullName; Build(); };
            SemanticProperties.SetDescription(link, $"Link {lib.FullName} so LabelForge can save there");
            buttons.Add(link);
        }
        var head = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 4 };
        head.Add(text, 0, 0);
        head.Add(open, 1, 0);
        var stack = new VerticalStackLayout { Spacing = 4, Children = { head, Theme.Wrap(buttons.ToArray()) } };
        if (_linking == lib.FullName) stack.Add(LinkPanel(lib, linked));
        if (_editing == lib.FullName && linked) stack.Add(HoldsPanel(lib));
        return stack;
    }

    /// <summary>What a linked library holds: rewrites its flag file.</summary>
    private View HoldsPanel(LibraryRepo lib)
    {
        var (choice, view) = KindChoice(lib.IsMarked ? lib.Holds : null, "holds-" + lib.FullName);
        var status = Theme.Secondary("");
        var save = Theme.FilledButton($"Save {LibraryFlag.FileName}", Theme.Icons.Save);
        save.Clicked += async (_, _) =>
        {
            if (choice() is not { } kind) { Say(status, "Choose one.", true); return; }
            save.IsEnabled = false;
            Say(status, "Saving on GitHub…");
            try { await _github.SetHoldsAsync(lib, kind); _editing = null; Rebuild(); }
            catch (Exception ex) { save.IsEnabled = true; Say(status, ex.Message, true); }
        };
        return Indented(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { Theme.Secondary($"A library holds one kind: its {LibraryFlag.FileName} file at the top of the repository says which."), view, save, status },
        });
    }

    /// <summary>One choice of the kind a library holds.</summary>
    private static (Func<string?> Chosen, View View) KindChoice(string? current, string group)
    {
        var stack = new VerticalStackLayout { Spacing = 0 };
        var buttons = new List<(string Kind, RadioButton Button)>();
        foreach (var (kind, label) in new[]
                 {
                     (LibraryFlag.Templates, "Templates: label layouts"),
                     (LibraryFlag.Conditions, "Modules: the pieces templates are built from (conditions)"),
                     (LibraryFlag.Labels, "Label store: the pages label QR codes link to"),
                 })
        {
            var b = new RadioButton { Content = label, GroupName = group, IsChecked = kind == current };
            buttons.Add((kind, b));
            stack.Add(b);
        }
        return (() => buttons.FirstOrDefault(b => b.Button.IsChecked).Kind, stack);
    }

    private static View Indented(View content)
    {
        var rule = new BoxView { WidthRequest = 3, CornerRadius = 1.5, HorizontalOptions = LayoutOptions.Start }.Bg(Theme.OutlineVariant);
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12, Margin = new Thickness(8, 0, 0, 8) };
        grid.Add(rule, 0, 0);
        grid.Add(content, 1, 0);
        return grid;
    }

    /// <summary>Linking one library: a token for only that repository, Contents read and write; for a repository
    /// without a flag file, also what it will hold (written into the flag).</summary>
    private View LinkPanel(LibraryRepo lib, bool renewing)
    {
        var repo = lib.FullName;
        var make = Theme.Tonal($"Make {(renewing ? "a new" : "the")} token for {repo.Split('/').Last()} on GitHub", Theme.Icons.OpenInNew);
        make.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri(_github.LinkTokenUrl(repo)));
        var stack = new VerticalStackLayout { Spacing = 8 };
        if (renewing)
            stack.Add(Theme.Secondary("For a token that expired, was revoked, or is about to run out. The current token stays in use until the new one checks out; afterwards, revoke the old one on GitHub (Manage tokens)."));
        Func<string?> chosen = () => null;
        if (!lib.IsMarked && !renewing)
        {
            var (c, view) = KindChoice(null, "link-" + repo);
            chosen = c;
            stack.Add(Theme.Body($"What will it hold? (Written into its {LibraryFlag.FileName} if it has none.)"));
            stack.Add(view);
        }
        stack.Add(Theme.Body($"On GitHub (LabelForge fills in the form): under Repository access choose \"Only select repositories\" → {repo}. The permission is Contents: read and write. Tap Generate token, copy it, and come back."));
        stack.Add(make);
        stack.Add(TokenEntry(renewing ? "Paste & replace" : "Paste & link", async token =>
        {
            if (!lib.IsMarked && !renewing && chosen() is null) throw new ArgumentException("Choose what it will hold first.");
            _note = await _github.LinkAsync(repo, token, chosen());
            _linking = null;
            Rebuild();
        }));
        return Indented(stack);
    }

    // ---- 3. a new library on GitHub, or one added by name

    // ---- 4. the data repositories labtrack pushes to (read only)

    private void AddData(VerticalStackLayout card)
    {
        card.Add(Theme.SectionTitle("4. Data repositories (labtrack)"));
        card.Add(Theme.Secondary("Where labtrack pushes its graphs. LabelForge reads them to look up the code on a label and print a new one with "
            + "what is recorded now — a slide's stains, where it is kept. It never writes to them. A public one needs no token."));
        foreach (var repo in _data.All)
        {
            var remove = Theme.TextButton("Remove", Theme.Icons.Delete);
            var name = repo.Name;
            remove.Clicked += async (_, _) => { await _data.ForgetAsync(name); Rebuild(); };
            var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
            row.Add(new VerticalStackLayout { Children = { Theme.Body(repo.Name), Theme.Secondary(repo.Private ? "private" : "public") } }, 0, 0);
            row.Add(remove, 1, 0);
            card.Add(row);
        }
        var typed = new Entry { Placeholder = "owner/name, or its address", Keyboard = Keyboard.Url, IsSpellCheckEnabled = false };
        var token = new Entry { Placeholder = "github_pat_… (only for a private one)", IsPassword = true, IsSpellCheckEnabled = false };
        var status = Theme.Secondary("");
        var make = Theme.TextButton("Make a token on GitHub", Theme.Icons.OpenInNew);
        make.Clicked += async (_, _) =>
        {
            if (LabDomain.GitHub.Repository.ReadName(typed.Text ?? "") is { } repo)
                await Launcher.Default.OpenAsync(new Uri(LabDomain.GitHub.Repository.TokenPage("LabelForge", repo)));
            else Say(status, "Write the repository's name first (owner/name).", true);
        };
        var add = Theme.Tonal("Add it", Theme.Icons.Add);
        add.Clicked += async (_, _) =>
        {
            add.IsEnabled = false;
            Say(status, "Asking GitHub…");
            try
            {
                var known = await _data.AddAsync(typed.Text ?? "", token.Text);
                _note = $"{known.Name} is added. Scanning a label's code now looks it up there.";
                Rebuild();
            }
            catch (Exception ex) { add.IsEnabled = true; Say(status, ex.Message, true); }
        };
        card.Add(Theme.Field("Repository", typed, "The same one labtrack pushes to (Settings → GitHub there).", out _));
        card.Add(Theme.Field("Token", token, "Contents: read. On GitHub's page choose Only select repositories and this one.", out _));
        card.Add(Theme.Wrap(make, add));
        card.Add(status);
    }

    private void AddNew(VerticalStackLayout card)
    {
        card.Add(Theme.SectionTitle("3. Add a library"));
        if (_github.AccountUser is { } who)
        {
            var taken = _github.Libraries.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var suggested = LibraryRepos.SuggestedName;
            for (var i = 2; taken.Contains(suggested); i++) suggested = $"{LibraryRepos.SuggestedName}-{i}";
            var name = new Entry { Text = suggested, Keyboard = Keyboard.Url, IsSpellCheckEnabled = false };
            var priv = new CheckBox { IsChecked = false, VerticalOptions = LayoutOptions.Center };
            SemanticProperties.SetDescription(priv, "Private repository");
            var privRow = new HorizontalStackLayout
            {
                Spacing = 4,
                Children = { priv, new Label { Text = "Private (a label's link then opens only for people with access)", VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }.Fg(Theme.OnSurface) },
            };
            var (kind, kindView) = KindChoice(LibraryFlag.Templates, "new-library");
            var status = Theme.Secondary("");
            var create = Theme.FilledButton("Make it on GitHub", Theme.Icons.Add);
            create.Clicked += async (_, _) =>
            {
                if (LibraryRepos.NameProblem(name.Text) is { } problem) { Say(status, problem, true); return; }
                if (kind() is not { } holds) { Say(status, "Choose what it will hold.", true); return; }
                create.IsEnabled = false;
                Say(status, "Making it on GitHub…");
                try
                {
                    var repo = await _github.CreateLibraryAsync(name.Text!, priv.IsChecked, holds);
                    _linking = repo.FullName; // next: link it, so LabelForge can save there
                    Rebuild();
                }
                catch (Exception ex) { create.IsEnabled = true; Say(status, ex.Message, true); }
            };
            card.Add(Theme.Field("New library", name, $"Made on {who}'s account; then link it (step 2) so LabelForge can save there.", out _));
            card.Add(privRow);
            card.Add(Theme.Secondary("It will hold (one kind per library):"));
            card.Add(kindView);
            card.Add(create);
            card.Add(status);
        }
        else
            card.Add(Theme.Secondary("Connect to GitHub (step 1) to make a new library from here."));

        var other = new Entry { Placeholder = "owner/name", Keyboard = Keyboard.Url, IsSpellCheckEnabled = false };
        var otherStatus = Theme.Secondary("");
        var add = Theme.Outlined("Add to the list", Theme.Icons.Add);
        async Task AddTyped()
        {
            if (string.IsNullOrWhiteSpace(other.Text)) { Say(otherStatus, "Enter owner/name, or paste the repository's GitHub address.", true); return; }
            add.IsEnabled = false;
            Say(otherStatus, "Looking it up…");
            try { await _github.AddAsync(other.Text!); Rebuild(); }
            catch (Exception ex) { add.IsEnabled = true; Say(otherStatus, ex.Message, true); }
        }
        add.Clicked += async (_, _) => await AddTyped();
        other.Completed += async (_, _) => await AddTyped();
        card.Add(Theme.Field("Existing repository", other, "owner/name or its GitHub address, e.g. a library someone shared with you.", out _));
        card.Add(add);
        card.Add(otherStatus);
    }

    // ---- helpers

    /// <summary>A token box with its button: empty box = paste from the clipboard. The clipboard is cleared after.</summary>
    private static View TokenEntry(string button, Func<string, Task> use)
    {
        var token = new Entry { Placeholder = "github_pat_…", IsPassword = true, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
        SemanticProperties.SetDescription(token, "GitHub token");
        var status = Theme.Secondary("");
        var go = Theme.FilledButton(button, Theme.Icons.Paste);
        go.Clicked += async (_, _) =>
        {
            var value = token.Text;
            if (string.IsNullOrWhiteSpace(value)) { try { value = await Clipboard.Default.GetTextAsync(); } catch { } }
            if (string.IsNullOrWhiteSpace(value)) { Say(status, "Copy the token on GitHub first, then tap this again (or paste it in the box).", true); return; }
            go.IsEnabled = false;
            Say(status, "Checking the token…");
            try
            {
                await use(value);
                try { await Clipboard.Default.SetTextAsync(""); } catch { } // don't leave the token on the clipboard
            }
            catch (Exception ex) { go.IsEnabled = true; Say(status, ex.Message, true); }
        };
        return new VerticalStackLayout
        {
            Spacing = 6,
            Children = { Theme.Field("Token (or leave empty to paste from the clipboard)", token, "Kept in this phone's secure storage. Revoke it on GitHub any time.", out _), go, status },
        };
    }

    private static Button ManageTokens()
    {
        var manage = Theme.TextButton("Manage tokens on GitHub", Theme.Icons.OpenInNew);
        manage.Clicked += async (_, _) => await Launcher.Default.OpenAsync(new Uri("https://github.com/settings/personal-access-tokens"));
        return manage;
    }

    /// <summary>"expires 22 Dec 2027", "expires in 5 days", "expired on …"; null when not known.</summary>
    private static string? ExpiryText(DateTimeOffset? at)
    {
        if (at is not { } when) return null;
        var days = (when - DateTimeOffset.Now).TotalDays;
        var date = when.ToLocalTime().ToString("d MMM yyyy");
        return days < 0 ? $"stopped working ({date}: expired or revoked): make a new one (New token)."
            : days < 30 ? $"expires in {Math.Max(1, (int)Math.Ceiling(days))} day{((int)Math.Ceiling(days) == 1 ? "" : "s")} ({date}): make a new one soon (New token)."
            : $"expires {date}.";
    }

    private static Label ExpiryLabel(DateTimeOffset? at, string text)
    {
        var soon = at is { } w && (w - DateTimeOffset.Now).TotalDays < 30;
        var label = Theme.Secondary(text);
        if (soon) label.Fg(Theme.Error);
        return label;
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
