using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AppGroup {
    internal static class AppsFolder {
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        private interface IShellItemX {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItemX ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
            [PreserveSig] int GetAttributes(uint mask, out uint attribs);
            [PreserveSig] int Compare(IShellItemX psi, uint hint, out int order);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70629033-e363-4a28-a567-0db78006e6d7")]
        private interface IEnumShellItemsX {
            [PreserveSig] int Next(uint celt, out IShellItemX rgelt, out uint pceltFetched);
            [PreserveSig] int Skip(uint celt);
            [PreserveSig] int Reset();
            [PreserveSig] int Clone(out IEnumShellItemsX ppenum);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItemX item);

        private const uint SIGDN_NORMALDISPLAY = 0x00000000;
        private const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;

        private static string? GetName(IShellItemX item, uint kind) {
            if (item.GetDisplayName(kind, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        // Same data as Get-StartApps filtered to "PackageFamily!App", without starting PowerShell
        public static Task<List<(string Name, string Id)>> GetStoreAppsAsync() {
            var tcs = new TaskCompletionSource<List<(string Name, string Id)>>();
            var t = new Thread(() => {
                var result = new List<(string Name, string Id)>();
                try {
                    Guid iidItem = typeof(IShellItemX).GUID;
                    SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iidItem, out var folder);

                    Guid bhidEnum = new("94f60519-2850-4924-aa5a-d15e84868039");
                    Guid iidEnum = typeof(IEnumShellItemsX).GUID;
                    if (folder.BindToHandler(IntPtr.Zero, ref bhidEnum, ref iidEnum, out IntPtr pEnum) == 0 && pEnum != IntPtr.Zero) {
                        var en = (IEnumShellItemsX)Marshal.GetObjectForIUnknown(pEnum);
                        Marshal.Release(pEnum);
                        while (en.Next(1, out var item, out uint fetched) == 0 && fetched == 1) {
                            string? name = GetName(item, SIGDN_NORMALDISPLAY);
                            string? id = GetName(item, SIGDN_PARENTRELATIVEPARSING);
                            if (!string.IsNullOrWhiteSpace(name) && id != null && id.Contains('!'))
                                result.Add((name.Trim(), id));
                            Marshal.ReleaseComObject(item);
                        }
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AppsFolder: {ex.Message}"); }
                tcs.SetResult(result);
            });
            t.SetApartmentState(ApartmentState.STA);   // shell enumeration likes STA
            t.IsBackground = true;
            t.Start();
            return tcs.Task;
        }
    }
}