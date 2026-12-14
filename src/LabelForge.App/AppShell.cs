using LabelForge.App.Services;
using LabelForge.App.UI;

namespace LabelForge.App;

public class AppShell : Shell
{
    public AppShell(JobPage job, TemplatesPage templates, PrinterPage printer)
    {
        var tabs = new TabBar();
        tabs.Items.Add(new ShellContent { Title = "Print", Content = job, Route = "print" });
        tabs.Items.Add(new ShellContent { Title = "Templates", Content = templates, Route = "templates" });
        tabs.Items.Add(new ShellContent { Title = "Printer", Content = printer, Route = "printer" });
        Items.Add(tabs);

        Shortcuts.Handler += cmd =>
        {
            var index = cmd switch { Shortcuts.TabPrint => 0, Shortcuts.TabTemplates => 1, Shortcuts.TabPrinter => 2, _ => -1 };
            if (index < 0) return false;
            tabs.CurrentItem = tabs.Items[index];
            return true;
        };
    }

    public void ShowPrintTab() => Items[0].CurrentItem = Items[0].Items[0];
}
