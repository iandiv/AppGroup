using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AppGroup {
    /// <summary>
    /// Single place that starts apps for both a normal click (PopupWindow.TryLaunchApp)
    /// and Launch All (JsonConfigHelper.LaunchAll), so the two behave the same.
    /// </summary>
    internal static class AppLauncher {
        private static readonly object _envLock = new object();

        public static void Launch(string path, string args) {
            // Pick up PATH changes made after AppGroup started (e.g. installing Scoop
            // adds scoop\shims to the user PATH). Children inherit this process's PATH.
            RefreshPathFromRegistry();

            // Folders must not go through the hidden cmd.exe: Explorer inherits the
            // hidden show state and the folder window disappears (issue #174).
            if (Directory.Exists(path)) {
                Process.Start(new ProcessStartInfo {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Normal
                })?.Close();
                return;
            }

            string? workingDirectory = Path.GetDirectoryName(path);

            var psi = new ProcessStartInfo {
                FileName = "cmd.exe",
                Arguments = $"/c start \"\" \"{path}\" {args}",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
                psi.WorkingDirectory = workingDirectory;

            Process.Start(psi)?.Close();
        }

        /// <summary>
        /// Rebuilds this process's PATH as Machine PATH + User PATH (what a fresh logon
        /// would give), then appends any entries only the current process has so nothing
        /// is lost. Duplicates are removed.
        /// </summary>
        private static void RefreshPathFromRegistry() {
            try {
                lock (_envLock) {
                    string machine = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) ?? "";
                    string user = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
                    string current = Environment.GetEnvironmentVariable("Path") ?? "";

                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var merged = new List<string>();
                    foreach (string part in (machine + ";" + user + ";" + current)
                                 .Split(';', StringSplitOptions.RemoveEmptyEntries)) {
                        string entry = Environment.ExpandEnvironmentVariables(part.Trim());
                        if (entry.Length == 0) continue;
                        if (seen.Add(entry.TrimEnd('\\'))) merged.Add(entry);
                    }

                    Environment.SetEnvironmentVariable("Path", string.Join(';', merged));
                }
            }
            catch (Exception ex) {
                // Never block a launch because the PATH refresh failed.
                Debug.WriteLine($"PATH refresh failed: {ex.Message}");
            }
        }
    }
}