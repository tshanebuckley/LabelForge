namespace LabelForge.App;

public class App : Application
{
    private readonly AppShell _shell;

    public App(AppShell shell) => _shell = shell;

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(_shell) { Title = "LabelForge" };
}
