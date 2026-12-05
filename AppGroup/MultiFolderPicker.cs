using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace AppGroup {
    internal static class MultiFolderPicker {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
    string path, IntPtr pbc, ref Guid riid, out IShellItem item);

        /// <summary>Picks one folder. startFolder (optional) is where the dialog opens. Returns null if cancelled.</summary>
        public static string PickFolder(IntPtr owner, string title = "Select folder", string startFolder = null) {
            var dialog = (IFileOpenDialog)new FileOpenDialogCom();
            try {
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts | 0x20 /*PICKFOLDERS*/ | 0x40 /*FORCEFILESYSTEM*/);
                dialog.SetTitle(title);

                if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder)) {
                    try {
                        var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");   // IShellItem
                        SHCreateItemFromParsingName(startFolder, IntPtr.Zero, ref iid, out IShellItem start);
                        dialog.SetFolder(start);
                        Marshal.ReleaseComObject(start);
                    }
                    catch { }   // fall back to the dialog's default location
                }

                if (dialog.Show(owner) != 0) return null;   // cancelled or failed

                dialog.GetResult(out IShellItem item);
                item.GetDisplayName(0x80058000 /*SIGDN_FILESYSPATH*/, out IntPtr p);
                string path = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return string.IsNullOrEmpty(path) ? null : path;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
        public static List<string> PickFiles(IntPtr owner, string title = "Select files") {
            var result = new List<string>();
            var dialog = (IFileOpenDialog)new FileOpenDialogCom();
            IntPtr spec = IntPtr.Zero;
            var strings = new List<IntPtr>();
            try {
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts
                    | 0x200      /*ALLOWMULTISELECT*/
                    | 0x40       /*FORCEFILESYSTEM*/
                    | 0x800      /*PATHMUSTEXIST*/
                    | 0x1000     /*FILEMUSTEXIST*/
                    | 0x100000); /*NODEREFERENCELINKS: return the .lnk itself, not its target*/
                dialog.SetTitle(title);

                // COMDLG_FILTERSPEC[2] = { pszName, pszSpec } x 2
                string[] f = {
            "Programs and shortcuts (*.exe;*.lnk;*.url)", "*.exe;*.lnk;*.url",
            "All files (*.*)", "*.*"
        };
                spec = Marshal.AllocCoTaskMem(f.Length * IntPtr.Size);
                for (int i = 0; i < f.Length; i++) {
                    IntPtr s = Marshal.StringToCoTaskMemUni(f[i]);
                    strings.Add(s);
                    Marshal.WriteIntPtr(spec, i * IntPtr.Size, s);
                }
                dialog.SetFileTypes(2, spec);
                dialog.SetFileTypeIndex(1);   // 1-based: first filter is the default

                if (dialog.Show(owner) != 0) return result;   // cancelled or failed

                dialog.GetResults(out IShellItemArray items);
                items.GetCount(out uint count);
                for (uint i = 0; i < count; i++) {
                    items.GetItemAt(i, out IShellItem item);
                    item.GetDisplayName(0x80058000 /*SIGDN_FILESYSPATH*/, out IntPtr p);
                    string path = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(path)) result.Add(path);
                }
            }
            finally {
                foreach (var s in strings) Marshal.FreeCoTaskMem(s);
                if (spec != IntPtr.Zero) Marshal.FreeCoTaskMem(spec);
                Marshal.ReleaseComObject(dialog);
            }
            return result;
        }
        public static List<string> Pick(IntPtr owner, string title = "Select folders") {
            var result = new List<string>();
            var dialog = (IFileOpenDialog)new FileOpenDialogCom();
            try {
                dialog.GetOptions(out uint opts);
                dialog.SetOptions(opts | 0x20 /*PICKFOLDERS*/ | 0x200 /*ALLOWMULTISELECT*/ | 0x40 /*FORCEFILESYSTEM*/);
                dialog.SetTitle(title);

                if (dialog.Show(owner) != 0) return result;   // cancelled or failed

                dialog.GetResults(out IShellItemArray items);
                items.GetCount(out uint count);
                for (uint i = 0; i < count; i++) {
                    items.GetItemAt(i, out IShellItem item);
                    item.GetDisplayName(0x80058000 /*SIGDN_FILESYSPATH*/, out IntPtr p);
                    string path = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(path)) result.Add(path);
                }
            }
            finally { Marshal.ReleaseComObject(dialog); }
            return result;
        }

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialogCom { }

        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog {
            [PreserveSig] int Show(IntPtr hwnd);
            void SetFileTypes(uint c, IntPtr spec);
            void SetFileTypeIndex(uint i);
            void GetFileTypeIndex(out uint i);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint fos);
            void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem si);
            void SetFolder(IShellItem si);
            void GetFolder(out IShellItem si);
            void GetCurrentSelection(out IShellItem si);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem si);
            void AddPlace(IShellItem si, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IShellItemArray items);
            void GetSelectedItems(out IShellItemArray items);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem si);
            void GetDisplayName(uint sigdn, out IntPtr name);
            void GetAttributes(uint mask, out uint attrs);
            void Compare(IShellItem si, uint hint, out int order);
        }

        [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
            void GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
            void GetAttributes(int flags, uint mask, out uint attrs);
            void GetCount(out uint count);
            void GetItemAt(uint index, out IShellItem si);
            void EnumItems(out IntPtr enumerator);
        }
    }
}