using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading.Tasks;

namespace AppGroup {
    // Shell places for the "Places" tab of the Add items dialog: virtual folders (This PC, Recycle Bin, ...) and the known folders.
    // A virtual folder has no file to add, so it becomes a small .lnk whose target is the shell item itself
    // (the same shortcut Explorer makes), kept in <data>\Places. Known folders are real directories and are added by path.
    internal static class ShellPlaces {
        // Some places are not parseable under one name on every Windows build (Control Panel hosted ones, Quick access/Home,
        // Fonts), so each has several candidate names; the first one the shell accepts is used (Resolve).
        // If none parses, the shortcut launches explorer.exe with Launch instead.
        internal sealed class Place {
            internal Place(string name, string launch, params string[] candidates) { Name = name; Launch = launch; Candidates = candidates; }
            internal string Name { get; }
            internal string Launch { get; }
            internal string[] Candidates { get; }
            internal string? Parsing { get; set; }   // the candidate the shell accepted, null until Resolve() or if none did
            internal bool Resolved { get; set; }

            // Known folders are real directories: added by path (like Browse > Folder), no shortcut needed
            internal string? FolderPath { get; init; }
            internal static Place ForFolder(string name, string path) => new(name, "") { FolderPath = path };
        }

        private static string? GetKnownFolder(Guid id) {
            IntPtr p = IntPtr.Zero;
            try {
                if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return null;
                return Marshal.PtrToStringUni(p);
            }
            catch { return null; }
            finally { if (p != IntPtr.Zero) CoTaskMemFree(p); }
        }

        private const string CP = "::{21EC2020-3AEA-1069-A2DD-08002B30309D}";            // Control Panel, all items

        // The Places tab, in this order. Virtual places get several parse candidates; the rest are real folders
        // (known folder ids), which the folder handling treats like any folder item.
        private static readonly (string Name, Place? Virtual, Guid Folder)[] Defs = {
            ("All Control Panel Items", new Place("All Control Panel Items", "shell:ControlPanelFolder",
                CP, "shell:ControlPanelFolder"), default),
            ("Windows Tools", null, new Guid("D0384E7D-BAC3-4797-8F14-CBA229B392B5")),   // Common Administrative Tools
            ("This PC", new Place("This PC", "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
                "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "shell:MyComputerFolder"), default),
            ("All apps", null, new Guid("0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8")),        // Start Menu\Programs (all users)
            ("Desktop", null, new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641")),
            ("Downloads", null, new Guid("374DE290-123F-4565-9164-39C4925E467B")),
            ("Documents", null, new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7")),
            ("Pictures", null, new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB")),
            ("Network", new Place("Network", "shell:NetworkPlacesFolder",
                "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "shell:NetworkPlacesFolder"), default),
            ("Recycle Bin", new Place("Recycle Bin", "shell:RecycleBinFolder",
                "::{645FF040-5081-101B-9F08-00AA002F954E}", "shell:RecycleBinFolder"), default),
            ("Recent", null, new Guid("AE50C081-EBD2-438A-8655-8A092E34987A")),
        };

        // The Places list for this PC (a folder that doesn't exist here is skipped). Safe off the UI thread.
        internal static List<Place> Load() {
            var list = new List<Place>();
            foreach (var (name, virt, folderId) in Defs) {
                if (virt != null) { list.Add(virt); continue; }
                string? path = GetKnownFolder(folderId);
                if (path != null && Directory.Exists(path)) list.Add(Place.ForFolder(name, path));
            }
            return list;
        }

        internal static string ExplorerExe =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        // Finds the first candidate name the shell can parse. UI (STA) thread; cheap and cached on the Place.
        internal static void Resolve(Place p) {
            if (p.Resolved) return;
            p.Resolved = true;
            if (p.FolderPath != null) { p.Parsing = p.FolderPath; return; }   // a real folder: its path is its name
            foreach (string c in p.Candidates) {
                IntPtr pidl = IntPtr.Zero;
                try {
                    if (SHParseDisplayName(c, IntPtr.Zero, out pidl, 0, out _) == 0 && pidl != IntPtr.Zero) {
                        p.Parsing = c;
                        break;
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ShellPlaces '{p.Name}' '{c}': {ex.Message}"); }
                finally { if (pidl != IntPtr.Zero) CoTaskMemFree(pidl); }
            }
            System.Diagnostics.Debug.WriteLine($"ShellPlaces '{p.Name}' -> {p.Parsing ?? "no candidate parsed (explorer.exe fallback)"}");
        }

        internal static string FolderPath => Path.Combine(AppPaths.BaseDataPath, "Places");

        // Returns the .lnk for the place, creating it the first time. Call on the UI (STA) thread.
        // Shell item shortcut when the shell parses one of the names, otherwise explorer.exe + Launch (always launchable).
        internal static string? EnsureShortcut(Place p) {
            try {
                Directory.CreateDirectory(FolderPath);
                string lnk = Path.Combine(FolderPath, p.Name + ".lnk");
                if (File.Exists(lnk)) return lnk;

                Resolve(p);
                IntPtr pidl = IntPtr.Zero;
                try {
                    var link = (IShellLinkW)new CShellLink();
                    if (p.Parsing != null && SHParseDisplayName(p.Parsing, IntPtr.Zero, out pidl, 0, out _) == 0 && pidl != IntPtr.Zero) {
                        link.SetIDList(pidl);
                    }
                    else {
                        link.SetPath(ExplorerExe);
                        link.SetArguments(p.Launch);
                    }
                    link.SetDescription(p.Name);
                    ((IPersistFile)link).Save(lnk, true);
                    return File.Exists(lnk) ? lnk : null;
                }
                finally { if (pidl != IntPtr.Zero) CoTaskMemFree(pidl); }
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"ShellPlaces '{p.Name}': {ex.Message}");
                return null;
            }
        }

        // The place's own shell icon as a png next to the shortcut (null if it can't be extracted)
        internal static async Task<string?> EnsureIconAsync(Place p) {
            try {
                Resolve(p);
                string png = Path.Combine(FolderPath, p.Name + ".png");
                if (File.Exists(png)) return png;
                byte[]? bytes = await Task.Run(() => IconHelper.ExtractRowIconPng(p.Parsing ?? ExplorerExe, 64));
                if (bytes == null) return null;
                Directory.CreateDirectory(FolderPath);
                await File.WriteAllBytesAsync(png, bytes);
                return png;
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"ShellPlaces icon '{p.Name}': {ex.Message}");
                return null;
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        // Full vtable (order matters)
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class CShellLink { }

        // in ShellPlaces
        internal static bool IsPlace(string p) =>
            p.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            && p.StartsWith(FolderPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

}