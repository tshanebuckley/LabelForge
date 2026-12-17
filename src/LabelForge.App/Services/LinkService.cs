#if ANDROID
using LabLink;
using LabLink.Maui;
using LabelForge.Core.Conditions;
using LabelForge.Core.Jobs;
using LabelForge.Core.Schema;

namespace LabelForge.App.Services;

public enum LinkPhase { None, Waiting, Connected, Sending, Closed }

/// <summary>
/// The link to a desktop program (lablink): scanning the program's QR code starts it; the phone advertises over
/// Bluetooth LE until the program connects and both prove they saw the code. Then each scanned label can be sent as
/// a YAML message (its details, each documented with what it means); the program answers accepted or refused, with
/// a note. The link ends when either side is done, after a minute of silence, or when the code expires.
/// One link at a time, shared by the whole app.
/// </summary>
public sealed class LinkService
{
    public static LinkService Current { get; } = new();

    private AndroidSender? _sender;
    private TaskCompletionSource<(bool Accepted, string Note)>? _reply;

    public LinkPhase Phase { get; private set; } = LinkPhase.None;
    /// <summary>The desktop program's name, as its QR code says.</summary>
    public string App { get; private set; } = "";
    /// <summary>The message kind LabelForge sends this program (one of those its code lists).</summary>
    public string Kind { get; private set; } = "";
    public DateTimeOffset Expires { get; private set; }
    /// <summary>Why the last link ended, or why it couldn't start.</summary>
    public string Status { get; private set; } = "";
    public int Sent { get; private set; }
    public const int MaxMessages = 32;

    /// <summary>Raised on the main thread whenever the link's state changes.</summary>
    public event Action? Changed;

    public bool IsActive => Phase is LinkPhase.Waiting or LinkPhase.Connected or LinkPhase.Sending;
    public bool CanSend => Phase == LinkPhase.Connected && Sent < MaxMessages;

    public static bool IsLinkCode(string? text) => text?.TrimStart().StartsWith("LABLINK1:", StringComparison.Ordinal) == true;

    /// <summary>Starts a link from a scanned code. Returns null, or why it couldn't start.</summary>
    public async Task<string?> StartAsync(string qrText)
    {
        Stop("replaced by a new link");
        Session session;
        try { session = Session.Sender(qrText.Trim()); }
        catch (LabLinkException e) { return Set(LinkPhase.None, "That desktop code can't be used: " + e.Message + " Show a new code on the desktop and scan it again."); }
        catch (DllNotFoundException) { return Set(LinkPhase.None, "The link library is missing from this build of LabelForge."); }

        var kind = LinkFields.ChooseKind(session.Kinds);
        if (kind is null) { session.Dispose(); return Set(LinkPhase.None, "That desktop program accepts no messages."); }
        if (!await EnsurePermissionsAsync()) { session.Dispose(); return Set(LinkPhase.None, "LabelForge needs the Nearby devices permission to link to the desktop."); }

        App = session.App;
        Kind = kind;
        Expires = session.Expires;
        Sent = 0;
        var context = Platform.CurrentActivity ?? Android.App.Application.Context;
        var sender = new AndroidSender(context, session);
        sender.Connected += () => OnMain(() => Set(LinkPhase.Connected, $"Linked to {App}."));
        sender.Reply += (accepted, note) => OnMain(() =>
        {
            Sent++;
            if (Phase == LinkPhase.Sending) Set(LinkPhase.Connected, $"Linked to {App}.");
            _reply?.TrySetResult((accepted, note));
        });
        sender.Closed += reason => OnMain(() =>
        {
            _reply?.TrySetResult((false, "The link closed: " + reason + "."));
            if (ReferenceEquals(_sender, sender)) { _sender = null; Set(LinkPhase.Closed, Describe(reason)); }
            sender.Dispose();
        });
        try { sender.Start(); }
        catch (Exception e) { sender.Dispose(); return Set(LinkPhase.None, "Couldn't start the link: " + e.Message); }
        _sender = sender;
        Set(LinkPhase.Waiting, $"Waiting for {App} to connect… keep this screen open.");
        return null;
    }

    /// <summary>Sends one scanned label's details and waits for the program's answer.</summary>
    public async Task<(bool Accepted, string Note)> SendAsync(QrData data, LabelSchema? schema, ConditionLibrary? library)
    {
        if (_sender is null || !CanSend) return (false, Phase == LinkPhase.Connected ? "This link has sent as many labels as it can: scan a new desktop code." : "Not linked.");
        var text = Message(data, schema, library);
        _reply = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Set(LinkPhase.Sending, $"Sending to {App}…");
        try { _sender.Send(text); }
        catch (Exception e)
        {
            Set(LinkPhase.Connected, $"Linked to {App}.");
            return (false, "Couldn't send: " + e.Message);
        }
        var done = await Task.WhenAny(_reply.Task, Task.Delay(TimeSpan.FromSeconds(70)));
        if (done != _reply.Task) { Set(LinkPhase.Connected, $"Linked to {App}."); return (false, $"{App} didn't answer."); }
        return await _reply.Task;
    }

    /// <summary>The YAML message for a scanned label (what <see cref="SendAsync"/> sends).</summary>
    public string Message(QrData data, LabelSchema? schema, ConditionLibrary? library)
    {
        var doc = new Document(Kind.Length > 0 ? Kind : LinkFields.PreferredKind)
        {
            SentBy = $"LabelForge {AppInfo.Current.VersionString}",
            Description = LinkFields.Description(data, schema),
        };
        foreach (var f in LinkFields.From(data, schema, library)) doc.Add(f.Name, f.Value, f.Doc);
        return doc.Text();
    }

    /// <summary>Ends the link and tells the desktop.</summary>
    public void Close()
    {
        if (_sender is null) { if (Phase != LinkPhase.None) Set(LinkPhase.None, ""); return; }
        try { _sender.Close(); } catch { Stop("closed"); }
    }

    private void Stop(string why)
    {
        var s = _sender;
        _sender = null;
        if (s is null) return;
        try { s.Close(); } catch { }
        try { s.Dispose(); } catch { }
    }

    private static string Describe(string reason) => reason switch
    {
        "done" => "The link is closed.",
        "expired" => "The desktop code expired: show a new one to link again.",
        "idle" => "The link closed after a minute without messages.",
        "bad proof" => "The link was refused: the desktop and the phone didn't share the same code.",
        "protocol error" => "The link failed (a garbled message). Scan a new desktop code.",
        _ => "The link closed: " + reason + ".",
    };

    private string? Set(LinkPhase phase, string status)
    {
        Phase = phase;
        Status = status;
        Changed?.Invoke();
        return phase == LinkPhase.None ? status : null;
    }

    private static void OnMain(Action a) => MainThread.BeginInvokeOnMainThread(a);

    /// <summary>Android 12+: advertising and connecting over Bluetooth ("Nearby devices").</summary>
    private sealed class BleAdvertise : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(31)
                ? new[] { (Android.Manifest.Permission.BluetoothAdvertise, true), (Android.Manifest.Permission.BluetoothConnect, true) }
                : new[] { (Android.Manifest.Permission.Bluetooth, false), (Android.Manifest.Permission.BluetoothAdmin, false) };
    }

    private static async Task<bool> EnsurePermissionsAsync()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<BleAdvertise>();
            if (status != PermissionStatus.Granted) status = await Permissions.RequestAsync<BleAdvertise>();
            return status == PermissionStatus.Granted;
        }
        catch { return false; }
    }
}
#endif
