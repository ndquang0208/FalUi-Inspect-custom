using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows;
using FlaUInspect.Core;
using FlaUInspect.Core.Logger;
using FlaUInspect.Settings;
using FlaUInspect.ViewModels;
using FlaUInspect.Views;
using Microsoft.Extensions.DependencyInjection;

namespace FlaUInspect;

public partial class App {

    public static IServiceProvider Services { get; private set; } = null!;
    public static FlaUiAppOptions FlaUiAppOptions { get; } = new ();

    public static InternalLogger Logger { get; } = new ();

    protected override void OnStartup(StartupEventArgs e) {
        StartFileLog();
        base.OnStartup(e);

        ServiceCollection services = new ();
        services.AddSingleton<ISettingsService<FlaUiAppSettings>>(_ => new JsonSettingsService<FlaUiAppSettings>(Path.Combine(AppContext.BaseDirectory, $"appsettings.json")));
        Services = services.BuildServiceProvider();

        ISettingsService<FlaUiAppSettings> settingsService = Services.GetRequiredService<ISettingsService<FlaUiAppSettings>>();
        FlaUiAppSettings flaUiAppSettings = settingsService.Load();
        ApplyAppOption(flaUiAppSettings);

        //InternalLogger logger = new ();
        Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        StartupViewModel startupViewModel = new ();
        StartupWindow startupWindow = new (Logger) { DataContext = startupViewModel };
        Current.MainWindow = startupWindow;
        startupWindow.Show();

        //Preload light theme
        SetTheme(flaUiAppSettings);

        Task.Run(() => startupViewModel.Init());

        return;
        AssemblyFileVersionAttribute? versionAttribute = Assembly.GetEntryAssembly()?.GetCustomAttribute(typeof(AssemblyFileVersionAttribute)) as AssemblyFileVersionAttribute;
        string applicationVersion = versionAttribute?.Version ?? "N/A";
        string windowHandle = string.Empty;

        if (e.Args.Length > 0) {
            windowHandle = e.Args[0];
        }

#if AUTOMATION_UIA3
        MainViewModel mainViewModel = new (AutomationType.UIA3, applicationVersion, windowHandle, logger);
        MainWindow mainWindow = new () { DataContext = mainViewModel };

        //Re-enable normal shutdown mode.
        Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        Current.MainWindow = mainWindow;
        mainWindow.Show();
#elif AUTOMATION_UIA2
        MainViewModel mainViewModel = new (AutomationType.UIA2, applicationVersion, windowHandle, logger);
        MainWindow mainWindow = new() { DataContext = mainViewModel };
        
        //Re-enable normal shutdown mode.
        Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        Current.MainWindow = mainWindow;
        mainWindow.Show();
#else
        // Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // ChooseVersionWindow dialog = new ();
        //
        // if (dialog.ShowDialog() == true) {
        //
        //     MainViewModel mainViewModel = new (dialog.SelectedAutomationType, applicationVersion, windowHandle, Logger);
        //     MainWindow mainWindow = new () { DataContext = mainViewModel };
        //
        //     //Re-enable normal shutdown mode.
        //     Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        //     Current.MainWindow = mainWindow;
        //     mainWindow.Show();
        // }
#endif
    }

    /// <summary>
    ///     log.txt next to the exe (see <see cref="FileLog" />). The handlers only log — they do not mark exceptions as
    ///     handled, so a crash still closes the app as before, but it now leaves its stack trace behind. A session that
    ///     ends without the "exited" line was killed, crashed, or froze (the watchdog line says which).
    /// </summary>
    private void StartFileLog() {
        FileLog.Initialize();

        DispatcherUnhandledException += (_, args) => FileLog.WriteFatal("Unhandled exception on the UI thread", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => FileLog.WriteFatal("Unhandled exception", args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) => FileLog.Write("ERROR", $"Unobserved task exception:{Environment.NewLine}{args.Exception}");
        Exit += (_, args) => {
            HoverManager.ClearOverlay();
            FileLog.Write("INFO", $"===== FlaUInspect exited (code {args.ApplicationExitCode}) =====");
        };

        FileLog.StartUiWatchdog(Dispatcher);
    }

    public static void ApplyAppOption(FlaUiAppSettings settings) {
        // Apply theme
        Current.Dispatcher.Invoke(() => {
            SetTheme(settings);
        });

        FlaUiAppSettings cloneSetting = (FlaUiAppSettings)settings.Clone();
        FlaUiAppOptions.HoverOverlay = CreateOverlayFactory("HoverOverlay", cloneSetting.HoverOverlay);
        FlaUiAppOptions.SelectionOverlay = CreateOverlayFactory("SelectionOverlay", cloneSetting.SelectionOverlay);
        FlaUiAppOptions.PickOverlay = CreateOverlayFactory("PickOverlay", cloneSetting.PickOverlay);
    }

    /// <summary>
    ///     Parses an overlay's settings once, here. The color and mode used to be parsed inside the factory lambda, so a
    ///     bad value (from appsettings.json or typed into the Settings dialog) threw every time an overlay was created,
    ///     including in the ProcessViewModel constructor and on every selection change, which closed the app. A value
    ///     that does not parse now falls back to the default overlay and is logged.
    /// </summary>
    private static Func<ElementOverlay?> CreateOverlayFactory(string name, OverlaySettings? overlay) {
        if (overlay == null) {
            return FlaUiAppOptions.DefaultOverlay;
        }

        try {
            Thickness margin = (Thickness)new ThicknessConverter().ConvertFromString(overlay.Margin)!;
            ElementOverlayConfiguration configuration = new (overlay.Size,
                                                             margin,
                                                             ColorTranslator.FromHtml(overlay.OverlayColor),
                                                             ElementOverlay.GetRectangleFactory(overlay.OverlayMode ?? string.Empty));
            return () => new ElementOverlay(configuration);
        } catch (Exception ex) {
            Logger.LogError($"{name} settings are invalid (Margin '{overlay.Margin}', Color '{overlay.OverlayColor}', "
                            + $"Mode '{overlay.OverlayMode}'), using the default overlay: {ex.Message}");
            return FlaUiAppOptions.DefaultOverlay;
        }
    }

    private static void SetTheme(FlaUiAppSettings settings) {
        ResourceDictionary newTheme = new();

        switch (settings.Theme) {
            case "Dark":
                newTheme.Source = new Uri("/FlaUInspect;component/Themes/DarkTheme.xaml", UriKind.Relative);
                break;
            default:
                newTheme.Source = new Uri("/FlaUInspect;component/Themes/LightTheme.xaml", UriKind.Relative);
                break;
        }

        // Remove existing theme dictionaries
        for (int i = Current.Resources.MergedDictionaries.Count - 1; i >= 0; i--) {
            ResourceDictionary dict = Current.Resources.MergedDictionaries[i];

            if (dict.Source != null && (dict.Source.OriginalString.Contains("Themes/DarkTheme.xaml") || dict.Source.OriginalString.Contains("Themes/LightTheme.xaml"))) {
                Current.Resources.MergedDictionaries.RemoveAt(i);
            }
        }

        // Add the new theme dictionary
        Current.Resources.MergedDictionaries.Add(newTheme);
    }
}