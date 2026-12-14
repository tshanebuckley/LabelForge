using LabelForge.App.Services;
using LabelForge.App.UI;

namespace LabelForge.App;

public class AppShell : Shell
{
    private readonly TabBar _tabs = new();

    public AppShell(JobPage job, ConditionsPage conditions, TemplatesPage templates, PrinterPage printer)
    {
        // Tab order follows the workflow: print (daily), conditions and templates (setup), printer (once).
        _tabs.Items.Add(new ShellContent { Title = "Print", Content = job, Route = "print", Icon = Glyph(Theme.Icons.Print) });
        _tabs.Items.Add(new ShellContent { Title = "Conditions", Content = conditions, Route = "conditions", Icon = Glyph(Theme.Icons.Science) });
        _tabs.Items.Add(new ShellContent { Title = "Templates", Content = templates, Route = "templates", Icon = Glyph(Theme.Icons.Label) });
        _tabs.Items.Add(new ShellContent { Title = "Printer", Content = printer, Route = "printer", Icon = Glyph(Theme.Icons.Bluetooth) });
        Items.Add(_tabs);

        SetNavBarIsVisible(job, false);
        SetNavBarIsVisible(conditions, false);
        SetNavBarIsVisible(templates, false);
        SetNavBarIsVisible(printer, false);
        this.SetAppThemeColor(Shell.TabBarBackgroundColorProperty, Theme.Surface.L, Theme.Surface.D);
        this.SetAppThemeColor(Shell.TabBarForegroundColorProperty, Theme.Primary.L, Theme.Primary.D);
        this.SetAppThemeColor(Shell.TabBarTitleColorProperty, Theme.Primary.L, Theme.Primary.D);
        this.SetAppThemeColor(Shell.TabBarUnselectedColorProperty, Theme.OnSurfaceVariant.L, Theme.OnSurfaceVariant.D);
        this.SetAppThemeColor(Shell.BackgroundColorProperty, Theme.Surface.L, Theme.Surface.D);
        this.SetAppThemeColor(Shell.ForegroundColorProperty, Theme.OnSurface.L, Theme.OnSurface.D);
        this.SetAppThemeColor(Shell.TitleColorProperty, Theme.OnSurface.L, Theme.OnSurface.D);

        Shortcuts.Handler += cmd =>
        {
            var index = cmd switch
            {
                Shortcuts.TabPrint => 0, Shortcuts.TabConditions => 1, Shortcuts.TabTemplates => 2, Shortcuts.TabPrinter => 3, _ => -1,
            };
            if (index < 0) return false;
            _tabs.CurrentItem = _tabs.Items[index];
            return true;
        };
    }

    private static FontImageSource Glyph(string glyph) => new() { Glyph = glyph, FontFamily = Theme.IconFont, Size = 22 };

    public void ShowPrintTab() => _tabs.CurrentItem = _tabs.Items[0];
}
