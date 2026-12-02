using System.IO;
using System.Text.Json;
using FlaUInspect.Core.Logger;

namespace FlaUInspect.Settings;

public sealed class JsonSettingsService<T> : ISettingsService<T> where T : class, new() {
    private readonly string _filePath;
    private readonly JsonSerializerOptions _options;

    public JsonSettingsService(string filePath) {
        _filePath = filePath;

        _options = new JsonSerializerOptions {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };
    }

    /// <summary>
    ///     A hand-edited or half-written appsettings.json used to throw out of App.OnStartup, so the app would not start
    ///     at all. A file that cannot be read or parsed now falls back to the defaults and is logged.
    /// </summary>
    public T Load() {
        if (!File.Exists(_filePath))
            return new T();

        try {
            string json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<T>(json, _options) ?? new T();
        } catch (Exception ex) {
            App.Logger.LogError($"Settings file '{_filePath}' could not be read, using defaults: {ex.Message}");
            return new T();
        }
    }

    public void Save(T settings) {
        string json = JsonSerializer.Serialize(settings, _options);
        File.WriteAllText(_filePath, json);
    }
}