using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace AppGroup {
    public class SettingsHelper {
        private const string STARTUP_REGISTRY_KEY = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string APP_NAME = "AppGroup";
        private static string SettingsPath => Path.Combine(AppPaths.BaseDataPath, "settings.json");

        public class AppSettings {
            public bool ShowSystemTrayIcon { get; set; } = true;
            public bool RunAtStartup { get; set; } = true;
            public bool UseGrayscaleIcon { get; set; } = false;
            public bool CheckForUpdatesOnStartup { get; set; } = true;
            public bool EnableWindowSlideAnimation { get; set; } = true;
            public bool EnableContentSlideAnimation { get; set; } = true;
            public string AppTheme { get; set; } = "System"; // "Light", "Dark", "System"
            public string PopupTheme { get; set; } = "WindowsMode";
            public bool PopupAccentBackground { get; set; } = true;
            public bool EnableLaunchAll { get; set; } = false;
            public string Language { get; set; } = "System"; // "System" (follow Windows) or a tag such as "es", "zh-CN"
        }


        private static AppSettings _currentSettings;
        // Write time and size of settings.json when _currentSettings was read; other processes can change the file.
        private static (DateTime Written, long Length) _loadedStamp;

        private static (DateTime, long) GetFileStamp() {
            var file = new FileInfo(SettingsPath);
            return file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;
        }

        /// <summary>
        /// Reads only the saved language, without the startup-registry side effects of LoadSettingsAsync,
        /// so every process (popups, jump-list helpers) can pick its language cheaply at start.
        /// </summary>
        public static string ReadSavedLanguage() {
            try {
                if (File.Exists(SettingsPath)) {
                    using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                    if (doc.RootElement.TryGetProperty("Language", out var value) && value.ValueKind == JsonValueKind.String)
                        return value.GetString() ?? "System";
                }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error reading saved language: {ex.Message}");
            }
            return "System";
        }

        /// <summary>
        /// Reads only the saved language, without the startup-registry side effects of LoadSettingsAsync,
        /// so every process (popups, jump-list helpers) can pick its language cheaply at start.
        /// </summary>
        public static string ReadSavedLanguage() {
            try {
                if (File.Exists(SettingsPath)) {
                    using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                    if (doc.RootElement.TryGetProperty("Language", out var value) && value.ValueKind == JsonValueKind.String)
                        return value.GetString() ?? "System";
                }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error reading saved language: {ex.Message}");
            }
            return "System";
        }

        public static async Task<AppSettings> LoadSettingsAsync() {
            try {
                var stamp = GetFileStamp();
                if (stamp == default) {   // no file yet
                    _currentSettings = new AppSettings();
                    await SaveSettingsAsync(_currentSettings);
                }
                else if (_currentSettings == null || stamp != _loadedStamp) {
                    string jsonContent = await File.ReadAllTextAsync(SettingsPath);
                    _currentSettings = JsonSerializer.Deserialize<AppSettings>(jsonContent) ?? new AppSettings();
                    _loadedStamp = stamp;
                }

                // Apply startup setting if this is the first time loading
                await EnsureStartupSettingIsApplied();
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error loading settings: {ex.Message}");
                _currentSettings = new AppSettings();
                _loadedStamp = default;   // read the file again next time
                // Even if loading failed, try to apply default startup setting
                await EnsureStartupSettingIsApplied();
            }

            return _currentSettings;
        }

        /// <summary>
        /// Ensures that the startup registry setting matches the configured setting
        /// </summary>
        private static async Task EnsureStartupSettingIsApplied() {
            try {
                bool isInRegistry = IsInStartupRegistry();

                if (_currentSettings.RunAtStartup && !isInRegistry) {
                    // Setting says run at startup but it's not in registry - add it
                    AddToStartup();
                    System.Diagnostics.Debug.WriteLine("Applied default startup setting: Added to startup");
                }
                else if (!_currentSettings.RunAtStartup && isInRegistry) {
                    // Setting says don't run at startup but it's in registry - remove it
                    RemoveFromStartup();
                    System.Diagnostics.Debug.WriteLine("Applied startup setting: Removed from startup");
                }
                // If they match, no action needed
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error ensuring startup setting is applied: {ex.Message}");
            }
        }

        public static void AddToStartup() {
            try {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                string startupCommand = $"\"{exePath}\" --silent";

                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(STARTUP_REGISTRY_KEY, true)) {
                    if (key != null) {
                        key.SetValue(APP_NAME, startupCommand, RegistryValueKind.String);
                        System.Diagnostics.Debug.WriteLine($"Added to startup: {startupCommand}");
                    }
                }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error adding to startup: {ex.Message}");
                throw;
            }
        }

        public static void RemoveFromStartup() {
            try {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(STARTUP_REGISTRY_KEY, true)) {
                    if (key != null) {
                        if (key.GetValue(APP_NAME) != null) {
                            key.DeleteValue(APP_NAME, false);
                            System.Diagnostics.Debug.WriteLine("Removed from startup");
                        }
                    }
                }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error removing from startup: {ex.Message}");
                throw;
            }
        }

        public static bool IsInStartupRegistry() {
            try {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(STARTUP_REGISTRY_KEY, false)) {
                    if (key != null) {
                        object value = key.GetValue(APP_NAME);
                        return value != null;
                    }
                }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error checking startup registry: {ex.Message}");
            }
            return false;
        }

        public static async Task SaveSettingsAsync(AppSettings settings) {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));

                var options = new JsonSerializerOptions {
                    WriteIndented = true
                };

                string jsonContent = JsonSerializer.Serialize(settings, options);
                await File.WriteAllTextAsync(SettingsPath, jsonContent);

                _currentSettings = settings;
                _loadedStamp = GetFileStamp();
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Error saving settings: {ex.Message}");
                _loadedStamp = default;   // the cached object may not match the file
            }
        }

        public static AppSettings GetCurrentSettings() {
            return _currentSettings ?? new AppSettings();
        }
    }
}