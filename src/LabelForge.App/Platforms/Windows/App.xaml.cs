namespace LabelForge.App.WinUI;

/// <summary>Windows entry point for the desktop test build.</summary>
public partial class App : MauiWinUIApplication
{
    public App() => InitializeComponent();

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
