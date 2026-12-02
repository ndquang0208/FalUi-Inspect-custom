using FlaUI.Core;
using FlaUI.UIA3;
using FlaUInspect.Core.Logger;

namespace FlaUInspect.Core;

/// <summary>
///     Caps how long one UIA call may block when the target app is hung or very slow. Many calls still run on the UI
///     thread (hover probe, tree expand, selection overlay), and with the UIA default transaction timeout of 20 s each
///     of them could freeze the inspector that long. A call that hits the cap throws a TimeoutException, which every
///     UIA call site already catches, exactly as it did after 20 s before.
///     UIA2 (managed System.Windows.Automation) has no such setting, so it is left untouched.
/// </summary>
public static class AutomationTimeouts {
    public static readonly TimeSpan Connection = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Transaction = TimeSpan.FromSeconds(5);

    public static T Apply<T>(T automation) where T : AutomationBase {
        if (automation is not UIA3Automation) {
            return automation;
        }

        try {
            automation.ConnectionTimeout = Connection;
            automation.TransactionTimeout = Transaction;
        } catch (Exception ex) {
            App.Logger.LogWarning($"Could not set UIA timeouts, keeping the defaults: {ex.Message}");
        }

        return automation;
    }
}
