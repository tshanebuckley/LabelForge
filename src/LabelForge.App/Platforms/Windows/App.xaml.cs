namespace LabelForge.App.WinUI;

/// <summary>Windows entry point for the desktop test build.</summary>
public partial class App : MauiWinUIApplication
{
    public App()
    {
        InitializeComponent();
        // XAML/UI-thread exceptions don't reach AppDomain.UnhandledException on WinUI.
        UnhandledException += (_, e) => LabelForge.App.Services.CrashLog.Write("WinUI.UnhandledException", e.Exception);
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
