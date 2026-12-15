#if ANDROID
using BradySdk;
#endif
using LabelForge.App.Services;
using LabelForge.App.UI;
using LabelForge.Core.Layout;
using Microsoft.Extensions.DependencyInjection;

namespace LabelForge.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        CrashLog.Install();
        try { return Build(); }
        catch (Exception ex) { CrashLog.Write("CreateMauiApp", ex); throw; }
    }

    private static MauiApp Build()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>()
               .ConfigureFonts(fonts => fonts.AddFont("MaterialIconsOutlined-Regular.ttf", LabelForge.App.UI.Theme.IconFont));
#if ANDROID
        builder.UseBradySdk(); // registers IBradySdk for dependency injection
        ZXing.Net.Maui.Controls.CameraViewExtensions.UseBarcodeReader(builder); // camera QR reader (Scan screen)
        builder.Services.AddSingleton<IPrinterService, BradyPrinterService>();
#else
        // Desktop test build: no Brady SDK; "printing" saves the exact images the printer would get.
        builder.Services.AddSingleton<IPrinterService, SimulatedPrinterService>();
#endif
#if WINDOWS
        WindowsKeyboard.Register(builder);
#endif

        builder.Services.AddSingleton<AppSettings>();
        builder.Services.AddSingleton<AppState>();
        builder.Services.AddSingleton<TemplateRepository>();
        builder.Services.AddSingleton<ConditionRepository>();
        builder.Services.AddSingleton<ITextMeasurer, SkiaTextMeasurer>();
        builder.Services.AddSingleton<StripRenderer>();
        builder.Services.AddSingleton<CloudConfig>();
#if ANDROID
        builder.Services.AddSingleton<IDocumentFiles, AndroidDocumentFiles>();
#else
        builder.Services.AddSingleton<IDocumentFiles, FolderDocumentFiles>();
#endif
        builder.Services.AddSingleton<GitHubLibraryService>();
        builder.Services.AddSingleton<RunRepository>();
        builder.Services.AddSingleton<TapeTracker>();
        builder.Services.AddSingleton<PrintStats>();

        builder.Services.AddSingleton<JobPage>();
        builder.Services.AddSingleton<TemplatesPage>();
        builder.Services.AddSingleton<ConditionsPage>();
        builder.Services.AddSingleton<PrinterPage>();
        builder.Services.AddSingleton<AboutPage>();
        builder.Services.AddSingleton<RootPage>();

        return builder.Build();
    }
}
