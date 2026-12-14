using Microsoft.Maui.ApplicationModel.DataTransfer;
using LabelForge.App.Services;

namespace LabelForge.App.UI;

/// <summary>
/// Shows a device sign-in code: copy it, open the sign-in page (in this phone's browser or on any other device),
/// paste it, approve. Closes by itself when the sign-in completes.
/// </summary>
public sealed class DeviceSignInPage : ContentPage
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly Label _status = Theme.Secondary("Getting a code…", 14);
    private readonly Label _code = new() { FontSize = 34, FontAttributes = FontAttributes.Bold, HorizontalOptions = LayoutOptions.Center, CharacterSpacing = 3 };
    private readonly Button _open = Theme.FilledButton("Copy code & open sign-in page", Theme.Icons.OpenInNew);

    /// <summary>Shows the page and waits; true if signed in.</summary>
    public static async Task<bool> RunAsync(INavigation nav, string service,
        Func<CancellationToken, Task<DeviceFlow.Code>> start, Func<DeviceFlow.Code, CancellationToken, Task> finish)
    {
        var page = new DeviceSignInPage(service);
        await nav.PushModalAsync(page, animated: false);
        page.Begin(start, finish);
        var ok = await page._done.Task;
        if (nav.ModalStack.Contains(page)) await nav.PopModalAsync(animated: false);
        return ok;
    }

    private DeviceSignInPage(string service)
    {
        this.Bg(Theme.Background);
        _code.Fg(Theme.OnSurface);
        _open.IsEnabled = false;
        var cancel = Theme.Outlined("Cancel");
        cancel.Clicked += (_, _) => { _cts.Cancel(); _done.TrySetResult(false); };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 32), Spacing = 16, MaximumWidthRequest = 560,
                Children =
                {
                    new Label { Text = $"Sign in to {service}", FontSize = 22, FontAttributes = FontAttributes.Bold }.Fg(Theme.OnSurface),
                    Theme.Body("1. Copy the code below and open the sign-in page.\n2. Paste the code there and approve LabelForge.\n3. Come back here: this screen closes by itself.\n\nYou can also enter the code on a computer, at the address shown."),
                    Theme.Card(new VerticalStackLayout { Spacing = 8, Children = { _code, _status } }),
                    _open,
                    cancel,
                },
            },
        };
    }

    private async void Begin(Func<CancellationToken, Task<DeviceFlow.Code>> start, Func<DeviceFlow.Code, CancellationToken, Task> finish)
    {
        try
        {
            var code = await start(_cts.Token);
            _code.Text = code.UserCode;
            _status.Text = $"Enter it at {code.VerificationUrl}\nWaiting for you to approve…";
            _open.IsEnabled = true;
            _open.Clicked += async (_, _) =>
            {
                try { await Clipboard.Default.SetTextAsync(code.UserCode); } catch { }
                try { await Launcher.Default.OpenAsync(new Uri(code.VerificationUrl)); }
                catch { _status.Text = $"Open {code.VerificationUrl} in a browser and enter the code."; }
            };
            await finish(code, _cts.Token);
            _done.TrySetResult(true);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { _done.TrySetResult(false); }
        catch (Exception ex)
        {
            _code.Text = "";
            _status.Text = ex.Message;
            _status.Fg(Theme.Error);
            _open.IsEnabled = false;
            // Leave the message up; Cancel closes.
        }
    }

    protected override bool OnBackButtonPressed()
    {
        _cts.Cancel();
        _done.TrySetResult(false);
        return true;
    }
}
