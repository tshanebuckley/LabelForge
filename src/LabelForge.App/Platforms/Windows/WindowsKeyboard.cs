using LabelForge.App.Services;
using Microsoft.Maui.LifecycleEvents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace LabelForge.App;

/// <summary>Same shortcuts as the Android build: Ctrl+P, Ctrl+S, F5/Ctrl+R, Ctrl+1/2/3/4.</summary>
internal static class WindowsKeyboard
{
    public static void Register(MauiAppBuilder builder) =>
        builder.ConfigureLifecycleEvents(events => events.AddWindows(w => w.OnActivated((window, _) =>
        {
            if (window.Content is not UIElement root || !Hooked.Add(root)) return;
            // handledEventsToo: still fires when a text box has focus.
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        })));

    private static readonly HashSet<UIElement> Hooked = new();

    private static void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                   .HasFlag(CoreVirtualKeyStates.Down);
        string? cmd = e.Key switch
        {
            VirtualKey.F5 => Shortcuts.Preview,
            VirtualKey.Left when !ctrl => Shortcuts.Previous,
            VirtualKey.Right when !ctrl => Shortcuts.Next,
            VirtualKey.Escape => Shortcuts.Close,
            VirtualKey.P when ctrl => Shortcuts.Print,
            VirtualKey.S when ctrl => Shortcuts.Save,
            VirtualKey.O when ctrl => Shortcuts.Open,
            VirtualKey.R when ctrl => Shortcuts.Preview,
            VirtualKey.Number1 when ctrl => Shortcuts.TabPrint,
            VirtualKey.Number2 when ctrl => Shortcuts.TabConditions,
            VirtualKey.Number3 when ctrl => Shortcuts.TabTemplates,
            VirtualKey.Number4 when ctrl => Shortcuts.TabPrinter,
            _ => null,
        };
        if (cmd is not null && Shortcuts.Raise(cmd)) e.Handled = true;
    }
}
