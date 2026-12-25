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
    private string _code = "";          // the desktop code of the current link
    private string _ignoredCode = "";   // the same code scanned again: logged once
    private Microsoft.Maui.Dispatching.IDispatcherTimer? _watch;   // while linking: Bluetooth connections, and a line now and then while waiting
    private DateTimeOffset _lastWaitLine;
    private DateTimeOffset _lastActivity;

    public LinkPhase Phase { get; private set; } = LinkPhase.None;
    /// <summary>The desktop program's name, as its QR code says.</summary>
    public string App { get; private set; } = "";
    /// <summary>The message kind LabelForge sends this program (one of those its code lists).</summary>
    public string Kind { get; private set; } = "";

    /// <summary>Every kind the desktop program said it accepts, so a document can be sent when it takes one.</summary>
    public IReadOnlyList<string> Kinds { get; private set; } = Array.Empty<string>();
    public DateTimeOffset Expires { get; private set; }
    /// <summary>Why the last link ended, or why it couldn't start.</summary>
    public string Status { get; private set; } = "";
    public int Sent { get; private set; }
    /// <summary>When the phone started advertising (waiting), and when the desktop finished the handshake.</summary>
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? ConnectedAt { get; private set; }
    /// <summary>Bluetooth LE connections the phone has while linking (name and address). The desktop shows up here
    /// as soon as it connects, before the handshake; other devices (the printer, a watch) are listed too.</summary>
    public IReadOnlyList<string> BluetoothConnections { get; private set; } = Array.Empty<string>();
    public const int MaxMessages = 32;

    /// <summary>Raised on the main thread whenever the link's state changes.</summary>
    public event Action? Changed;
    /// <summary>Raised on the main thread every second while linking (for the elapsed time on screen).</summary>
    public event Action? Ticked;

    public bool IsActive => Phase is LinkPhase.Waiting or LinkPhase.Connected or LinkPhase.Sending;
    public bool CanSend => Phase == LinkPhase.Connected && Sent < MaxMessages;

    public static bool IsLinkCode(string? text) => text?.TrimStart().StartsWith("LABLINK1:", StringComparison.Ordinal) == true;

    /// <summary>Starts a link from a scanned code. Returns null, or why it couldn't start.</summary>
    /// <summary>True when this is the code of the link already running (the camera still sees the desktop's code):
    /// it is ignored, because a second start would drop the first link while the desktop connects to it.</summary>
    public bool IsCurrentCode(string text) => IsActive && text.Trim() == _code;

    public async Task<string?> StartAsync(string qrText)
    {
        var code = qrText.Trim();
        if (IsCurrentCode(code))
        {
            if (_ignoredCode != code) { _ignoredCode = code; LinkLog.Add("The same desktop code was scanned again: ignored (the link to it is already running)."); }
            return null;
        }
        LinkLog.Add($"Desktop code scanned ({code.Length} characters).");
        if (_sender is not null) { LinkLog.Add("A new desktop code replaces the current link."); Stop("replaced by a new link"); }
        Session session;
        try { session = Session.Sender(code); }
        catch (LabLinkException e) { LinkLog.Add("The code was refused: " + e.Message); return Set(LinkPhase.None, "That desktop code can't be used: " + e.Message + " Show a new code on the desktop and scan it again."); }
        catch (DllNotFoundException e) { LinkLog.Add("The lablink core library didn't load: " + e.Message); return Set(LinkPhase.None, "The link library is missing from this build of LabelForge."); }
        catch (Exception e) { LinkLog.Add("Reading the code failed: " + e); return Set(LinkPhase.None, "That desktop code can't be used: " + e.Message); }

        LinkLog.Add($"Program \"{session.App}\", accepts [{string.Join(", ", session.Kinds)}], code valid until {session.Expires.ToLocalTime():HH:mm:ss} ({(session.Expires - DateTimeOffset.Now).TotalSeconds:0} s left), service {session.ServiceUuid}.");
        var kind = LinkFields.ChooseKind(session.Kinds);
        if (kind is null) { session.Dispose(); LinkLog.Add("No kind LabelForge can send."); return Set(LinkPhase.None, "That desktop program accepts no messages."); }
        LinkLog.Add($"LabelForge will send \"{kind}\".");
        if (!await EnsurePermissionsAsync()) { session.Dispose(); LinkLog.Add("Nearby devices permission: not granted."); return Set(LinkPhase.None, "LabelForge needs the Nearby devices permission to link to the desktop."); }
        LinkLog.Add("Nearby devices permission: granted.");

        App = session.App;
        Kind = kind;
        Kinds = session.Kinds.ToList();
        Expires = session.Expires;
        Sent = 0;
        ConnectedAt = null;
        BluetoothConnections = Array.Empty<string>();
        var context = Platform.CurrentActivity ?? Android.App.Application.Context;
        var sender = new AndroidSender(context, session);
        // lablink 0.1.2 says what its Bluetooth side sees (each device that connects, subscribes or writes, and
        // which one proved the code's key): into the link's log, so a link that doesn't come up can be read there.
        sender.Log += line => OnMain(() => LinkLog.Add($"lablink: {line}"));
        sender.Connected += () => OnMain(() =>
        {
            if (!ReferenceEquals(_sender, sender)) return;
            ConnectedAt = _lastActivity = DateTimeOffset.Now;
            LinkLog.Add($"Handshake done: linked to {App} after {(ConnectedAt.Value - StartedAt).TotalSeconds:0.0} s.");
            Set(LinkPhase.Connected, $"Linked to {App}.");
        });
        sender.Reply += (accepted, note) => OnMain(() =>
        {
            if (!ReferenceEquals(_sender, sender)) return;
            Sent++;
            _lastActivity = DateTimeOffset.Now;
            LinkLog.Add($"{App} answered message {Sent}: {(accepted ? "accepted" : "not accepted")}{(note.Length > 0 ? " — " + note : "")}.");
            if (Phase == LinkPhase.Sending) Set(LinkPhase.Connected, $"Linked to {App}.");
            _reply?.TrySetResult((accepted, note));
        });
        sender.Closed += reason => OnMain(() =>
        {
            var current = ReferenceEquals(_sender, sender);
            LinkLog.Add($"Link closed: {reason}{(current ? "" : " (an earlier link)")}{(ConnectedAt is null && current ? $"; the handshake never finished ({(DateTimeOffset.Now - StartedAt).TotalSeconds:0} s after advertising started)" : "")}.");
            _reply?.TrySetResult((false, "The link closed: " + reason + "."));
            if (current) { _sender = null; StopWatch(); Set(LinkPhase.Closed, Describe(reason)); }
            try { sender.Dispose(); } catch { /* Stop may have disposed it already */ }
        });
        LinkLog.Add("Bluetooth: " + AdapterState(context));
        try { sender.Start(); }
        catch (Exception e)
        {
            LinkLog.Add("Advertising didn't start: " + e.Message);
            sender.Dispose();
            return Set(LinkPhase.None, "Couldn't start the link: " + e.Message);
        }
        _sender = sender;
        _code = code;
        _ignoredCode = "";
        StartedAt = _lastWaitLine = _lastActivity = DateTimeOffset.Now;
        LinkLog.Add($"Advertising the link service; waiting for {App} to find the phone and connect.");
        StartWatch(context);
        Set(LinkPhase.Waiting, $"Waiting for {App} to connect… keep this screen open.");
        return null;
    }

    /// <summary>Sends one scanned label's details and waits for the program's answer.</summary>
    public async Task<(bool Accepted, string Note)> SendAsync(QrData data, LabelSchema? schema, ConditionLibrary? library, LabDomain.Doc? document = null)
    {
        if (_sender is null || !CanSend) return (false, Phase == LinkPhase.Connected ? "This link has sent as many labels as it can: scan a new desktop code." : "Not linked.");
        var text = Message(data, schema, library, document);
        _reply = new TaskCompletionSource<(bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Set(LinkPhase.Sending, $"Sending to {App}…");
        var started = DateTimeOffset.Now;
        LinkLog.Add($"Sending message {Sent + 1} (\"{Kind}\", {System.Text.Encoding.UTF8.GetByteCount(text)} bytes, label from {data.TemplateId}).");
        try { _sender.Send(text); }
        catch (Exception e)
        {
            LinkLog.Add("Sending failed: " + e.Message);
            Set(LinkPhase.Connected, $"Linked to {App}.");
            return (false, "Couldn't send: " + e.Message);
        }
        var done = await Task.WhenAny(_reply.Task, Task.Delay(TimeSpan.FromSeconds(70)));
        if (done != _reply.Task)
        {
            LinkLog.Add($"No answer from {App} within 70 s.");
            Set(LinkPhase.Connected, $"Linked to {App}.");
            return (false, $"{App} didn't answer.");
        }
        var answer = await _reply.Task;
        LinkLog.Add($"Round trip: {(DateTimeOffset.Now - started).TotalSeconds:0.0} s.");
        return answer;
    }

    /// <summary>The YAML message for a scanned label (what <see cref="SendAsync"/> sends).</summary>
    public string Message(QrData data, LabelSchema? schema, ConditionLibrary? library, LabDomain.Doc? document = null)
    {
        // With labtrack's own document in hand and a desktop that takes one, the document goes: it says far more
        // than a label can hold (every condition with the time it began, the stains with their targets, the age),
        // and it says it in the vocabulary both ends already share, so nothing is mapped to anyone's field names.
        // A field value is a scalar, so it travels as its compact code.
        if (document is not null && LinkFields.DocumentKindOf(Kinds) is { } kind)
        {
            var carried = new Document(kind)
            {
                SentBy = $"LabelForge {AppInfo.Current.VersionString}",
                Description = LinkFields.DocumentDescription(document, schema),
            };
            carried.Add(LinkFields.DocumentField, document.Code(), "labtrack's own record of this thing, as a labdomain document.");
            return carried.Text();
        }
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
        LinkLog.Add("Unlink tapped: closing the link.");
        try { _sender.Close(); }
        catch (Exception e) { LinkLog.Add("Closing failed: " + e.Message); Stop("closed"); Set(LinkPhase.Closed, "The link is closed."); }
    }

    private void Stop(string why)
    {
        var s = _sender;
        _sender = null;
        StopWatch();
        if (s is null) return;
        LinkLog.Add("Link stopped: " + why + ".");
        try { s.Close(); } catch { }
        try { s.Dispose(); } catch { }
    }

    // ---- watching the link: Bluetooth connections (the desktop shows up before the handshake), and while waiting
    // a line every 15 s, so a link that never connects is visible in the log.

    private void StartWatch(Android.Content.Context context)
    {
        StopWatch();
        var timer = Application.Current?.Dispatcher.CreateTimer();
        if (timer is null) return;
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => Watch(context);
        _watch = timer;
        timer.Start();
    }

    private void StopWatch()
    {
        _watch?.Stop();
        _watch = null;
    }

    private int _watchTicks;
    private void Watch(Android.Content.Context context)
    {
        if (!IsActive) { StopWatch(); return; }
        var now = DateTimeOffset.Now;
        var changed = false;
        if (++_watchTicks % 2 == 0)
        {
            var seen = Connections(context);
            foreach (var d in seen.Except(BluetoothConnections)) LinkLog.Add("Bluetooth LE connection: " + d + ".");
            foreach (var d in BluetoothConnections.Except(seen)) LinkLog.Add("Bluetooth LE disconnected: " + d + ".");
            changed = !seen.SequenceEqual(BluetoothConnections);
            BluetoothConnections = seen;
        }
        if (Phase == LinkPhase.Waiting && now - _lastWaitLine >= TimeSpan.FromSeconds(15))
        {
            _lastWaitLine = now;
            LinkLog.Add($"Still waiting for {App}: {(now - StartedAt).TotalSeconds:0} s, {(BluetoothConnections.Count == 0 ? "no Bluetooth LE connections" : "connected: " + string.Join("; ", BluetoothConnections))}, code valid {(Expires - now).TotalSeconds:0} s more.");
        }
        else if (Phase == LinkPhase.Connected && now - _lastActivity >= TimeSpan.FromSeconds(45) && now - _lastWaitLine >= TimeSpan.FromSeconds(15))
        {
            _lastWaitLine = now;
            LinkLog.Add($"No messages for {(now - _lastActivity).TotalSeconds:0} s: lablink closes a link after 60 s without messages.");
        }
        if (changed) Changed?.Invoke();
        Ticked?.Invoke(); // the card's clock
    }

    private static IReadOnlyList<string> Connections(Android.Content.Context context)
    {
        try
        {
            var manager = (Android.Bluetooth.BluetoothManager?)context.GetSystemService(Android.Content.Context.BluetoothService);
            if (manager is null) return Array.Empty<string>();
            var devices = new List<Android.Bluetooth.BluetoothDevice>();
            try { devices.AddRange(manager.GetConnectedDevices(Android.Bluetooth.ProfileType.Gatt) ?? []); } catch { }
            try { devices.AddRange(manager.GetConnectedDevices(Android.Bluetooth.ProfileType.GattServer) ?? []); } catch { }
            return devices.Select(d => $"{(string.IsNullOrEmpty(d.Name) ? "unnamed device" : d.Name)} ({d.Address})")
                .Distinct().Order().ToList();
        }
        catch (Exception e) { return new[] { "(couldn't list: " + e.Message + ")" }; }
    }

    private static string AdapterState(Android.Content.Context context)
    {
        try
        {
            var adapter = ((Android.Bluetooth.BluetoothManager?)context.GetSystemService(Android.Content.Context.BluetoothService))?.Adapter;
            if (adapter is null) return "no Bluetooth adapter";
            return $"{(adapter.IsEnabled ? "on" : "OFF")}, LE advertising {(adapter.IsMultipleAdvertisementSupported ? "supported" : "not supported")}, Android {Android.OS.Build.VERSION.Release} (API {(int)Android.OS.Build.VERSION.SdkInt}).";
        }
        catch (Exception e) { return "couldn't read the adapter: " + e.Message; }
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
