#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using AppGroup.Extensibility;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace TaskbarSeparator;

public sealed class TaskbarSeparatorExtension : IAppGroupExtension, IElementAware
{
#pragma warning disable CS0067 // required by the contract, never raised here
    public event Action<string, string, string>? ActionRequested;
#pragma warning restore CS0067

    public void Configure(HostSettings settings) { }
    public Task ShowAsync(ShowRequest request) => Task.CompletedTask;
    public void CloseAll() { }
    public bool ContainsWindow(IntPtr hwnd) => false;
    public bool IsFlyoutOpen => false;

    private static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarSeparator");
    private static readonly string CountPath = Path.Combine(DataDir, "count.txt");

    private static readonly string IconPng = ExtractIcon();

    // Writes the embedded png to the data folder and returns its path.
    private static string ExtractIcon()
    {
        Directory.CreateDirectory(DataDir);
        var path = Path.Combine(DataDir, "TaskbarSeparator.Extension.png");
        using var s = typeof(TaskbarSeparatorExtension).Assembly
            .GetManifestResourceStream("TaskbarSeparator.Extension.png")!;
        using var f = File.Create(path);
        s.CopyTo(f);
        return path;
    }
    private const string DialogXaml = @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
      xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' ColumnSpacing='24'>
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width='Auto'/>
        <ColumnDefinition Width='*'/>
    </Grid.ColumnDefinitions>

    <StackPanel Spacing='8' VerticalAlignment='Center'>
        <Border x:Name='DragCard' CanDrag='True' Width='96' Height='96'
                BorderThickness='1' CornerRadius='5'
                BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}'
                Background='{ThemeResource CardBackgroundFillColorDefault}'>
            <Grid Width='72' Height='72'>
                <Grid.Clip><RectangleGeometry Rect='0,0,72,72'/></Grid.Clip>
                <Image x:Name='CardIcon' Stretch='Fill' RenderTransformOrigin='0.5,0.5'/>
            </Grid>
        </Border>
        <TextBlock Text='Drag this icon to your taskbar' Width='96' FontSize='11'
                   TextWrapping='Wrap' TextAlignment='Center'
                   Foreground='{ThemeResource TextFillColorSecondaryBrush}'/>
    </StackPanel>

    <StackPanel Grid.Column='1' Spacing='16' VerticalAlignment='Center'>
        <StackPanel Spacing='4'>
            <Grid>
                <TextBlock Text='Height'/>
                <TextBlock x:Name='StretchLabel' Text='100%' HorizontalAlignment='Right'
                           Foreground='{ThemeResource TextFillColorSecondaryBrush}'/>
            </Grid>
            <Slider x:Name='StretchSlider' Minimum='10' Maximum='160' StepFrequency='10' Value='100'/>
        </StackPanel>
        <StackPanel Spacing='4'>
            <Grid>
                <TextBlock Text='Rotation'/>
                <TextBlock x:Name='RotateLabel' Text='0°' HorizontalAlignment='Right'
                           Foreground='{ThemeResource TextFillColorSecondaryBrush}'/>
            </Grid>
            <Slider x:Name='RotateSlider' Minimum='0' Maximum='90' StepFrequency='90' TickFrequency='90'
                    TickPlacement='Outside' Value='0'/>
        </StackPanel>
        <StackPanel Spacing='4'>
            <Grid>
                <TextBlock Text='Opacity'/>
                <TextBlock x:Name='OpacityLabel' Text='100%' HorizontalAlignment='Right'
                           Foreground='{ThemeResource TextFillColorSecondaryBrush}'/>
            </Grid>
            <Slider x:Name='OpacitySlider' Minimum='10' Maximum='100' StepFrequency='10' Value='100'/>
        </StackPanel>
    </StackPanel>
</Grid>";

    public void ElementCreated(string key, ElementContext ctx)
    {
        if (key != "separatorButton" || ctx.Root is not MenuFlyoutItem item) return;
        item.Click += async (_, _) =>
        {
            try
            {
                var body = (FrameworkElement)XamlReader.Load(DialogXaml);
                var img = (Image)body.FindName("CardIcon");
                img.Source = new BitmapImage(new Uri(IconPng));
                var stretch = (Slider)body.FindName("StretchSlider");
                var rotate = (Slider)body.FindName("RotateSlider");
                var opacity = (Slider)body.FindName("OpacitySlider");
                var stretchLabel = (TextBlock)body.FindName("StretchLabel");
                var rotateLabel = (TextBlock)body.FindName("RotateLabel");
                var opacityLabel = (TextBlock)body.FindName("OpacityLabel");

                // Preview order matches the saved icon: stretch first, then rotate.
                var scale = new ScaleTransform();
                var angle = new RotateTransform();
                var group = new TransformGroup();
                group.Children.Add(scale);
                group.Children.Add(angle);
                img.RenderTransform = group;

                stretch.ValueChanged += (_, args) =>
                {
                    scale.ScaleY = args.NewValue / 100.0;
                    stretchLabel.Text = $"{(int)args.NewValue}%";
                };
                rotate.ValueChanged += (_, args) =>
                {
                    angle.Angle = args.NewValue;
                    rotateLabel.Text = $"{(int)args.NewValue}°";
                };
                opacity.ValueChanged += (_, args) =>
                {
                    img.Opacity = args.NewValue / 100.0;
                    opacityLabel.Text = $"{(int)args.NewValue}%";
                };
                if (body.FindName("DragCard") is UIElement card)
                {
                    card.DragStarting += (s, e) => Card_DragStarting(s, e, (int)stretch.Value, (int)rotate.Value, (int)opacity.Value);
                }
                await ctx.ShowDialogAsync("Taskbar separator", body, showClose: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TaskbarSeparator: {ex.Message}");
            }
        };
    }

    // Same mechanism as HomePage.GroupIcon_DragStarting: stage the .lnk in %Temp%
    // (StorageFile can't always open files elsewhere), hand it over as a Link drop.
    // The temp .lnk is intentionally never deleted: the shell's Link drop points back at it,
    // which is also why each number needs its own file.
    private static async void Card_DragStarting(UIElement sender, DragStartingEventArgs e, int percent, int rotation, int opacity)
    {
        var deferral = e.GetDeferral();
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "AppGroup", "DragTemp");
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(DataDir);
            int n = PickNumber(dir);   // reuse an unpinned temp shortcut, else take a new number
            string temp = Path.Combine(dir, NameFor(n) + ".lnk");
            await CreateShortcutAsync(temp, n, percent, rotation, opacity);

            var file = await StorageFile.GetFileFromPathAsync(temp);
            e.Data.SetStorageItems(new List<IStorageItem> { file });
            e.AllowedOperations = DataPackageOperation.Link;
            e.Data.RequestedOperation = DataPackageOperation.Link;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"TaskbarSeparator drag error: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    // Name always reads "Taskbar Separator"; the number is encoded by repeating an invisible
    // character (U+00A0 no-break space, same as Alt+255): n = 1 + number of trailing U+00A0 characters.
    private const string BaseName = "Taskbar Separator";
    private const char Pad = '\u00A0';

    private static string NameFor(int n) => BaseName + new string(Pad, Math.Max(0, n - 1));

    private static int NumberFrom(string suffix) => suffix.Length + 1;

    private static readonly string PinnedDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    private static readonly Regex NameRx = new("^Taskbar Separator(\u00A0*)$", RegexOptions.IgnoreCase);

    // Lowest number whose temp shortcut exists and isn't pinned; otherwise the next unused number.
    private static int PickNumber(string tempDir)
    {
        var pinnedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pinnedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(PinnedDir))
                foreach (var f in Directory.GetFiles(PinnedDir, "*.lnk"))
                {
                    pinnedNames.Add(Path.GetFileNameWithoutExtension(f));
                    var id = GetAppId(f);
                    if (id != null) pinnedIds.Add(id);
                }
        }
        catch (Exception ex) { Debug.WriteLine($"TaskbarSeparator pinned scan: {ex.Message}"); }

        bool IsPinned(int n) => pinnedNames.Contains(NameFor(n)) || pinnedIds.Contains($"TaskbarSeparator.{n}");

        var free = new List<int>();
        foreach (var f in Directory.GetFiles(tempDir, "*.lnk"))
        {
            var m = NameRx.Match(Path.GetFileNameWithoutExtension(f));
            if (!m.Success) continue;
            int n = NumberFrom(m.Groups[1].Value);
            if (!IsPinned(n)) free.Add(n);
        }
        if (free.Count > 0) { free.Sort(); return free[0]; }

        int next = ReadCount();
        while (IsPinned(next)) next++;
        File.WriteAllText(CountPath, (next + 1).ToString());
        return next;
    }

    private static string? GetAppId(string lnkPath)
    {
        var link = new ShellLink();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0);   // STGM_READ
            var key = new PropertyKey { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
            ((IPropertyStore)link).GetValue(ref key, out PropVariant pv);
            try { return pv.vt == 31 && pv.ptr != IntPtr.Zero ? Marshal.PtrToStringUni(pv.ptr) : null; }
            finally { PropVariantClear(ref pv); }
        }
        catch { return null; }
        finally { Marshal.ReleaseComObject(link); }
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pv);

    private static int ReadCount() =>
        File.Exists(CountPath) && int.TryParse(File.ReadAllText(CountPath), out int n) && n > 0 ? n : 1;

    // Written fresh on every drag so the target follows the current AppGroup.exe path.
    private static async Task CreateShortcutAsync(string lnkPath, int n, int percent, int rotation, int opacity)
    {
        Directory.CreateDirectory(DataDir);

        // One .ico per height/rotation/opacity combination, created once and reused. Never overwritten or
        // deleted, so pinned separators keep their icon. Defaults keep the earlier file names.
        string name = $"Separator_{percent}" + (rotation == 0 ? "" : $"_{rotation}") + (opacity == 100 ? "" : $"_o{opacity}") + ".ico";
        string IcoPath = Path.Combine(DataDir, name);
        if (!File.Exists(IcoPath))
        {
            byte[] png = File.ReadAllBytes(IconPng);
            if (percent != 100 || rotation != 0 || opacity != 100) png = await RenderPngAsync(png, percent / 100.0, rotation, opacity);
            File.WriteAllBytes(IcoPath, BuildIconFromPng(png));
        }

        string exe = Environment.ProcessPath!;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic lnk = shell.CreateShortcut(lnkPath);
        lnk.TargetPath = exe;
        lnk.Arguments = "--silent";   // AppGroup exits immediately when --silent finds the running instance
        lnk.WorkingDirectory = Path.GetDirectoryName(exe)!;
        lnk.IconLocation = IcoPath + ",0";
        lnk.WindowStyle = 7;          // minimized
        lnk.Save();

        // Unique AppUserModelID per separator so the taskbar doesn't treat them as the same pin.
        SetAppId(lnkPath, $"TaskbarSeparator.{n}");
    }

    // Scales the png vertically by `factor` (width unchanged), centers it on a transparent canvas of
    // the original size (crops when taller, pads when shorter), then rotates clockwise by
    // `rotation` degrees (assumes a square png), then scales alpha by `opacity` percent.
    private static async Task<byte[]> RenderPngAsync(byte[] png, double factor, int rotation, int opacity)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(png.AsBuffer());
        var decoder = await BitmapDecoder.CreateAsync(input);
        int w = (int)decoder.PixelWidth, h = (int)decoder.PixelHeight;
        int sh = Math.Max(1, (int)Math.Round(h * factor));

        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)w,
            ScaledHeight = (uint)sh,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        var scaled = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();

        var canvas = new byte[w * h * 4];
        int off = (h - sh) / 2;   // negative when cropping
        for (int y = 0; y < h; y++)
        {
            int sy = y - off;
            if (sy < 0 || sy >= sh) continue;
            System.Buffer.BlockCopy(scaled, sy * w * 4, canvas, y * w * 4, w * 4);
        }

        if (rotation != 0 && w == h)
        {
            var rotated = new byte[canvas.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int dx, dy;
                    switch (rotation)
                    {
                        case 90: dx = w - 1 - y; dy = x; break;
                        case 180: dx = w - 1 - x; dy = h - 1 - y; break;
                        default: dx = y; dy = h - 1 - x; break;   // 270
                    }
                    System.Buffer.BlockCopy(canvas, (y * w + x) * 4, rotated, (dy * w + dx) * 4, 4);
                }
            canvas = rotated;
        }

        if (opacity != 100)
            for (int i = 3; i < canvas.Length; i += 4)
                canvas[i] = (byte)(canvas[i] * opacity / 100);

        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)w, (uint)h, 96, 96, canvas);
        await encoder.FlushAsync();

        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)output.Size, InputStreamOptions.None);
        return bytes;
    }

    // Wraps the png as-is in an .ico container (PNG-compressed entry, no decoding needed).
    private static byte[] BuildIconFromPng(byte[] png)
    {
        // width/height are big-endian ints at byte 16 and 20 of a PNG; 256 is stored as 0 in an ICO entry
        int w = (png[18] << 8) | png[19];
        int h = (png[22] << 8) | png[23];

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);                       // ICONDIR
        bw.Write((byte)(w >= 256 ? 0 : w)); bw.Write((byte)(h >= 256 ? 0 : h));            // ICONDIRENTRY
        bw.Write((byte)0); bw.Write((byte)0); bw.Write((short)1); bw.Write((short)32);
        bw.Write(png.Length); bw.Write(22);
        bw.Write(png);
        return ms.ToArray();
    }

    private static void SetAppId(string lnkPath, string appId)
    {
        var link = new ShellLink();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 2);   // STGM_READWRITE
            var store = (IPropertyStore)link;
            var key = new PropertyKey
            {
                fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),   // System.AppUserModel.ID
                pid = 5
            };
            var pv = new PropVariant { vt = 31, ptr = Marshal.StringToCoTaskMemUni(appId) };   // VT_LPWSTR
            try { store.SetValue(ref key, ref pv); store.Commit(); }
            finally { Marshal.FreeCoTaskMem(pv.ptr); }
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid g);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string f, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string f, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string f);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string f);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint c);
        void GetAt(uint i, out PropertyKey k);
        void GetValue(ref PropertyKey k, out PropVariant v);
        void SetValue(ref PropertyKey k, ref PropVariant v);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant { public ushort vt, r1, r2, r3; public IntPtr ptr, ptr2; }
}