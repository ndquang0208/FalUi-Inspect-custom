using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.EventHandlers;
using FlaUInspect.Core.Logger;
using Application = System.Windows.Application;

namespace FlaUInspect.Core;

/// <summary>
///     Registers / unregisters the UIA focus handler off the UI thread (MS recommends UIA calls outside the UI thread).
///     <para>
///         Start and Stop only record the wanted state and queue <see cref="ApplyWantedState" /> on one serial chain,
///         which reads the latest wanted state when it runs. A single click can call Start / Stop several times
///         (<c>SetMode()</c> runs once per changed toggle), and the earlier fire-and-forget version let a Stop run
///         before the Start's registration had finished. That handler was never unregistered: AUTO recorded every
///         focus twice, and focus events kept arriving after the mode, or the whole inspector window, was closed.
///     </para>
/// </summary>
public class FocusTrackingMode(AutomationBase? automation, Action<AutomationElement> onFocusChangedAction) {
    private readonly object _sync = new ();
    private AutomationElement? _currentFocusedElement;

    // Only touched inside ApplyWantedState, which the chain runs one at a time.
    private FocusChangedEventHandlerBase? _eventHandler;
    private Task _chain = Task.CompletedTask;
    private volatile bool _wanted;

    public void Start() {
        SetWanted(true);
    }

    public void Stop() {
        SetWanted(false);
    }

    private void SetWanted(bool wanted) {
        lock (_sync) {
            _wanted = wanted;
            _chain = _chain.ContinueWith(_ => ApplyWantedState(), TaskScheduler.Default);
        }
    }

    private void ApplyWantedState() {
        bool wanted = _wanted;

        if (wanted && _eventHandler == null) {
            try {
                _currentFocusedElement = null;
                _eventHandler = automation?.RegisterFocusChangedEvent(OnFocusChanged);
            } catch (Exception ex) {
                App.Logger.LogError($"Register focus handler failed: {ex.Message}");
            }
        } else if (!wanted && _eventHandler != null) {
            FocusChangedEventHandlerBase handler = _eventHandler;
            _eventHandler = null;
            try {
                automation?.UnregisterFocusChangedEvent(handler);
            } catch {
                // ignored
            }
        }
    }

    private void OnFocusChanged(AutomationElement? automationElement) {
        // Events already queued by UIA can still arrive between Stop and the unregister finishing.
        if (!_wanted) {
            return;
        }

        try {
            // Skip items in the current process
            // Like Inspect itself or the overlay window
            if (automationElement?.Properties.ProcessId == Environment.ProcessId) {
                return;
            }
        } catch {
            return;
        }

        if (!Equals(_currentFocusedElement, automationElement)) {
            _currentFocusedElement = automationElement;

            if (automationElement != null) {
                try {
                    Application.Current?.Dispatcher.Invoke(() => {
                        if (_wanted) {
                            onFocusChangedAction(automationElement);
                        }
                    });
                } catch (Exception ex) {
                    // App shutting down, or the action failed: never let it escape into the UIA callback thread.
                    App.Logger.LogError($"Focus changed handler failed: {ex.Message}");
                }
            }
        }
    }
}
