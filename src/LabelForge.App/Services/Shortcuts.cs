namespace LabelForge.App.Services;

/// <summary>Hardware-keyboard commands, raised by MainActivity and handled by whichever page is visible.</summary>
public static class Shortcuts
{
    public const string Print = "print", Save = "save", Preview = "preview";
    /// <summary>Arrow keys and Esc; only the label viewer handles these, so they reach text boxes otherwise.</summary>
    public const string Previous = "previous", Next = "next", Close = "close";
    public const string TabPrint = "tab-print", TabConditions = "tab-conditions", TabTemplates = "tab-templates", TabPrinter = "tab-printer", TabAbout = "tab-about";
    public const string Scan = "scan";
    public const string Open = "open";

    /// <summary>Handlers return true if they handled the command.</summary>
    public static event Func<string, bool>? Handler;

    public static bool Raise(string command)
    {
        if (Handler is null) return false;
        var handled = false;
        foreach (Func<string, bool> h in Handler.GetInvocationList())
            handled |= h(command);
        return handled;
    }
}
