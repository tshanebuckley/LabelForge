using Microsoft.Extensions.DependencyInjection;
using LabelForge.App.Services;

namespace LabelForge.App;

public class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        _services = services;
        LabelForge.App.UI.Theme.ApplyGlobalStyles(Resources);
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        try
        {
            // Pages are built here (not via App's constructor) so any exception they throw is logged.
            var root = _services.GetRequiredService<LabelForge.App.UI.RootPage>();
            return new Window(new NavigationPage(root)) { Title = "LabelForge" };
        }
        catch (Exception ex)
        {
            CrashLog.Write("CreateWindow", ex);
            throw;
        }
    }
}
