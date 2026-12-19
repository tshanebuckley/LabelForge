using Android.App;
using Android.Content.PM;
using Android.Views;
using LabelForge.App.Services;

namespace LabelForge.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density |
                           ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : MauiAppCompatActivity
{
    // Docked keyboard shortcuts:
    //   Ctrl+P print    Ctrl+S save values as template    F5 / Ctrl+R refresh preview
    //   Ctrl+1/2/3/4 switch tabs (Print, Conditions, Templates, Printer)
    // Results from Android's Save / Open screens (saved runs → Drive or a file).
    protected override void OnActivityResult(int requestCode, Result resultCode, Android.Content.Intent? data)
    {
        if (!AndroidDocumentFiles.OnActivityResult(requestCode, resultCode, data))
            base.OnActivityResult(requestCode, resultCode, data);
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        // A handheld barcode scanner typing a code while the Scan screen is open.
        if (e is not null && ScannerInput.Handle(e, this)) return true;
        if (e is { Action: KeyEventActions.Down, RepeatCount: 0 })
        {
            string? cmd = e.KeyCode switch
            {
                Keycode.F5 => Shortcuts.Preview,
                Keycode.DpadLeft when !e.IsCtrlPressed => Shortcuts.Previous,
                Keycode.DpadRight when !e.IsCtrlPressed => Shortcuts.Next,
                Keycode.Escape => Shortcuts.Close,
                Keycode.P when e.IsCtrlPressed => Shortcuts.Print,
                Keycode.S when e.IsCtrlPressed => Shortcuts.Save,
                Keycode.O when e.IsCtrlPressed => Shortcuts.Open,
                Keycode.R when e.IsCtrlPressed => Shortcuts.Preview,
                Keycode.Num1 when e.IsCtrlPressed => Shortcuts.TabPrint,
                Keycode.Num2 when e.IsCtrlPressed => Shortcuts.TabConditions,
                Keycode.Num3 when e.IsCtrlPressed => Shortcuts.TabTemplates,
                Keycode.Num4 when e.IsCtrlPressed => Shortcuts.TabPrinter,
                Keycode.Num5 when e.IsCtrlPressed => Shortcuts.Scan,
                Keycode.Num6 when e.IsCtrlPressed => Shortcuts.TabAbout,
                _ => null,
            };
            if (cmd is not null && Shortcuts.Raise(cmd)) return true;
        }
        return base.DispatchKeyEvent(e);
    }
}
