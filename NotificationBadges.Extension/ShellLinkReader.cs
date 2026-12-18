#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NotificationBadges;

/// <summary>Reads .lnk files through the shell's own IShellLink. Declared here because extensions cannot reach the host's ShellInterop.</summary>
internal static class ShellLinkReader
{
    public sealed class LinkInfo
    {
        public string? Target, Arguments, Description, IconPath, Aumid;
    }

    // Real IShellLinkW vtable order (18 methods).
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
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

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    // PKEY_AppUserModel_ID
    private static PROPERTYKEY PKeyAppUserModelId => new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint c);
        [PreserveSig] int GetAt(uint i, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        [PreserveSig] int Commit();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);

    public static LinkInfo? Read(string lnkPath)
    {
        object? obj = null;
        try
        {
            obj = new CShellLink();
            var link = (IShellLinkW)obj;
            ((IPersistFile)obj).Load(lnkPath, 0 /*STGM_READ*/);
            var info = new LinkInfo();
            var sb = new StringBuilder(1024);
            try { link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0); info.Target = sb.ToString(); } catch { }
            sb.Clear();
            try { link.GetArguments(sb, sb.Capacity); info.Arguments = sb.ToString(); } catch { }
            sb.Clear();
            try { link.GetDescription(sb, sb.Capacity); info.Description = sb.ToString(); } catch { }
            sb.Clear();
            try { link.GetIconLocation(sb, sb.Capacity, out _); info.IconPath = Environment.ExpandEnvironmentVariables(sb.ToString()); } catch { }
            try
            {
                if (obj is IPropertyStore ps)
                {
                    var key = PKeyAppUserModelId;
                    if (ps.GetValue(ref key, out var pv) == 0)
                    {
                        if (pv.vt == 31 /*VT_LPWSTR*/ && pv.p != IntPtr.Zero) info.Aumid = Marshal.PtrToStringUni(pv.p);
                        PropVariantClear(ref pv);
                    }
                }
            }
            catch { }
            return info;
        }
        catch { return null; }
        finally { if (obj != null) Marshal.ReleaseComObject(obj); }
    }
}
