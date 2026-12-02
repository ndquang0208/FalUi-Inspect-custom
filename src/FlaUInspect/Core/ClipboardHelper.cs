using System.Runtime.InteropServices;
using System.Windows;
using FlaUInspect.Core.Logger;

namespace FlaUInspect.Core;

/// <summary>
///     <see cref="Clipboard.SetText(string)" /> throws (CLIPBRD_E_CANT_OPEN) whenever another process holds the
///     clipboard open: RDP clipboard sync, Teams, clipboard managers. Thrown from a button command on the UI thread,
///     that closed the whole app. Every copy goes through here instead: a few retries, then log and report failure.
///     Must be called on the UI thread.
/// </summary>
public static class ClipboardHelper {
    private const int Attempts = 3;
    private const int RetryDelayMs = 50;

    public static bool TrySetText(string? text) {
        if (string.IsNullOrEmpty(text)) {
            return false;
        }

        for (int attempt = 1; attempt <= Attempts; attempt++) {
            try {
                Clipboard.SetText(text);
                return true;
            } catch (ExternalException ex) {
                // COMException derives from ExternalException.
                if (attempt == Attempts) {
                    App.Logger.LogError($"Copy to clipboard failed after {Attempts} attempts (clipboard busy?): {ex.Message}");
                    return false;
                }
                Thread.Sleep(RetryDelayMs);
            } catch (Exception ex) {
                App.Logger.LogError($"Copy to clipboard failed: {ex.Message}");
                return false;
            }
        }

        return false;
    }
}
