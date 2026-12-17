namespace LabelForge.App.UI;

/// <summary>
/// A screen shown inside <see cref="RootPage"/>'s tab area. Offers the same dialog and navigation
/// helpers a page would, routed through the root page.
/// </summary>
public abstract class TabView : ContentView
{
    public string Title { get; protected set; } = "";

    /// <summary>Called when this tab becomes visible.</summary>
    public virtual void OnShown() { }

    /// <summary>Called when another tab is selected.</summary>
    public virtual void OnHidden() { }

    private static Page Host => Application.Current?.Windows.FirstOrDefault()?.Page
                                ?? throw new InvalidOperationException("No window yet.");

    public new INavigation Navigation => Host.Navigation;

    protected Task<bool> DisplayAlertAsync(string title, string message, string accept, string cancel) =>
        Host.DisplayAlertAsync(title, message, accept, cancel);

    protected Task DisplayAlertAsync(string title, string message, string cancel) =>
        Host.DisplayAlertAsync(title, message, cancel);

    protected Task<string> DisplayPromptAsync(string title, string message, string accept = "OK", string cancel = "Cancel", string? initialValue = null) =>
        Host.DisplayPromptAsync(title, message, accept, cancel, initialValue: initialValue ?? "");

    protected Task<string> DisplayActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons) =>
        Host.DisplayActionSheetAsync(title, cancel, destruction, buttons);
}
