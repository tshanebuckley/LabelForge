namespace LabelForge.App;

public class App : Application
{
    private readonly AppShell _shell;

    public App(AppShell shell)
    {
        _shell = shell;
        LabelForge.App.UI.Theme.ApplyGlobalStyles(Resources);
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(_shell) { Title = "LabelForge" };
}
