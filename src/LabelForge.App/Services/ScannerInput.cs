#if ANDROID
using System.Text;
using Android.Views;

namespace LabelForge.App.Services;

/// <summary>
/// A handheld barcode scanner in keyboard mode (Bluetooth HID, or its USB / 2.4G receiver): it "types" what it
/// read, very fast, usually ending with Enter. While the Scan screen listens, the activity hands key presses here
/// before anything else; the characters are gathered until the typing stops for a moment (so line breaks inside a
/// QR code, which many scanners send as Enter, don't end the code early) and then given to the listener as one
/// scanned text. Nothing is taken while a text box has focus or nobody listens.
/// </summary>
public static class ScannerInput
{
    /// <summary>Typing paused this long: the code is complete.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);
    private static readonly StringBuilder Buffer = new();
    private static Timer? _timer;
    private static Action<string>? _listener;

    public static void Listen(Action<string> listener) => _listener = listener;

    public static void Stop(Action<string> listener)
    {
        if (_listener == listener) _listener = null;
        lock (Buffer) Buffer.Clear();
    }

    /// <summary>From MainActivity.DispatchKeyEvent: true when the key press was a scanner's and is taken.</summary>
    public static bool Handle(KeyEvent e, Android.App.Activity activity)
    {
        if (_listener is null) return false;
        if (activity.CurrentFocus is Android.Widget.EditText) return false;   // someone is typing into a box
        if (e.Device is { IsVirtual: true }) return false;                   // the on-screen keyboard

        string? text = null;
        if (e.Action == KeyEventActions.Multiple && e.KeyCode == Keycode.Unknown) text = e.Characters;
        else if (e.Action == KeyEventActions.Down)
        {
            if (e.KeyCode is Keycode.Enter or Keycode.NumpadEnter) text = "\n";
            else if (e.KeyCode == Keycode.Tab) text = "\t";
            else
            {
                var c = e.GetUnicodeChar(e.MetaState);
                if (c > 0 && (c & (int)KeyCharacterMap.CombiningAccent) == 0 && !e.IsCtrlPressed && !e.IsAltPressed)
                    text = char.ConvertFromUtf32(c);
            }
        }
        else if (e.Action == KeyEventActions.Up)
        {
            // the matching key-up of a character taken above
            lock (Buffer) return Buffer.Length > 0 && (e.GetUnicodeChar(e.MetaState) > 0 || e.KeyCode is Keycode.Enter or Keycode.NumpadEnter or Keycode.Tab);
        }
        if (text is null) return false;
        // A lone Enter or Tab with nothing gathered isn't a scan: leave it to the screen.
        lock (Buffer)
        {
            if (Buffer.Length == 0 && text is "\n" or "\t") return false;
            Buffer.Append(text);
        }
        _timer ??= new Timer(_ => Finish());
        _timer.Change(Pause, Timeout.InfiniteTimeSpan);
        return true;
    }

    private static void Finish()
    {
        string text;
        lock (Buffer)
        {
            text = Buffer.ToString().Replace("\r\n", "\n").Trim('\n', '\r', '\t', ' ');
            Buffer.Clear();
        }
        // a few stray key presses (a person typing on a keyboard) aren't a code
        if (text.Length < 4) return;
        var listener = _listener;
        if (listener is not null) MainThread.BeginInvokeOnMainThread(() => listener(text));
    }
}
#endif
