using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using W = System.Windows;

namespace PocketPlayer;

/// <summary>
/// Manages Windows Registry login auto-start entries.
/// </summary>
internal static class StartupManager
{
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string SettingsKey = @"Software\CodexPocketPlayer";
    private const string RunName = "CodexPocketPlayer";

    public static bool StartsAtLogin() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\" + StartupKey, RunName, null) is string;

    public static void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(StartupKey);
        using var settings = Registry.CurrentUser.CreateSubKey(SettingsKey);
        if (enabled)
        {
            run.SetValue(RunName, $"\"{Environment.ProcessPath}\" --background");
            settings.DeleteValue("AutoStartDisabled", throwOnMissingValue: false);
        }
        else
        {
            run.DeleteValue(RunName, throwOnMissingValue: false);
            settings.SetValue("AutoStartDisabled", 1, RegistryValueKind.DWord);
        }
    }
}

/// <summary>
/// Copies sensitive pairing invitations without polluting Windows clipboard history and auto-clears them.
/// </summary>
internal sealed class SecureClipboard
{
    private uint sequence;
    private DispatcherTimer? clearTimer;

    public bool CopyTemporary(string text, TimeSpan lifetime)
    {
        try
        {
            clearTimer?.Stop();
            var data = new W.DataObject(W.DataFormats.UnicodeText, text);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
            W.Clipboard.SetDataObject(data, copy: true);
            sequence = GetClipboardSequenceNumber();
            uint expected = sequence;
            clearTimer = new DispatcherTimer { Interval = lifetime };
            clearTimer.Tick += (_, _) =>
            {
                clearTimer.Stop();
                if (sequence == expected) ClearIfUnchanged();
            };
            clearTimer.Start();
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    public void ClearIfUnchanged()
    {
        clearTimer?.Stop();
        clearTimer = null;
        try
        {
            if (sequence != 0 && sequence == GetClipboardSequenceNumber()) W.Clipboard.Clear();
        }
        catch (ExternalException) { }
        finally { sequence = 0; }
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
