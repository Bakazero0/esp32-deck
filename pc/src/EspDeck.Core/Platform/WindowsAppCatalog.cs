using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace EspDeck.Core.Platform;

/// <summary>
/// Contenu du dossier virtuel « Applications » de Windows : programmes du menu Démarrer
/// et applications du Microsoft Store, dont le dossier n'est pas accessible autrement.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsAppCatalog : IAppCatalog
{
    public const string ShellPrefix = @"shell:AppsFolder\";

    public Task<IReadOnlyList<InstalledApp>> ListAsync() => RunSta(List);

    public Task LoadIconsAsync(IEnumerable<InstalledApp> apps, int size, Action<InstalledApp, SKBitmap?> onIcon, CancellationToken ct) =>
        RunSta(() =>
        {
            foreach (var app in apps)
            {
                if (ct.IsCancellationRequested) break;
                onIcon(app, GetIcon(app.ShellPath, size));
            }
            return true;
        });

    private static IReadOnlyList<InstalledApp> List()
    {
        var apps = new List<InstalledApp>();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
        foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
        {
            string name = item.Name, id = item.Path;
            var target = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
            var arguments = item.ExtendedProperty("System.Link.Arguments") as string;
            if (IsNoise(name, id, target)) continue;

            var (path, args) = Resolve(ShellPrefix + id, target, arguments);
            apps.Add(new InstalledApp(name, path, args, ShellPrefix + id));
        }
        return apps.Distinct().OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Désinstalleurs, pages web et documentations du menu Démarrer.</summary>
    internal static bool IsNoise(string name, string id, string? target) =>
        Uninstaller().IsMatch(name)
        || id.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        || NotAProgram().IsMatch(target ?? id);

    /// <summary>
    /// Préfère l'exécutable quand on le connaît : son nom sert à retrouver une fenêtre déjà ouverte.
    /// Les applications du Store n'ont que leur adresse dans le dossier Applications.
    /// </summary>
    internal static (string Path, string? Arguments) Resolve(string shellPath, string? target, string? arguments)
    {
        if (target is null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
            return (shellPath, null);

        // Discord et d'autres passent par "Update.exe --processStart Programme.exe"
        if (arguments is not null && ProcessStart().Match(arguments) is { Success: true } match)
        {
            var real = Path.Combine(Path.GetDirectoryName(target)!, match.Groups[1].Value);
            if (File.Exists(real)) return (real, null);
        }
        return (target, string.IsNullOrWhiteSpace(arguments) ? null : arguments);
    }

    [GeneratedRegex(@"^(uninstall|d[ée]sinstall)", RegexOptions.IgnoreCase)]
    private static partial Regex Uninstaller();

    [GeneratedRegex(@"\.(url|html?|chm|pdf|txt|rtf)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotAProgram();

    [GeneratedRegex(@"--processStart[ =]""?([^""\s]+\.exe)", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessStart();

    // Les objets de l'explorateur exigent un thread « STA »
    private static Task<T> RunSta<T>(Func<T> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(work()); }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    // --- Icônes ---

    private static SKBitmap? GetIcon(string shellPath, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref iid, out var factory) < 0) return null;
        try
        {
            if (factory.GetImage(new Size { Width = size, Height = size }, IconOnly, out var handle) < 0) return null;
            try { return ToBitmap(handle); }
            finally { DeleteObject(handle); }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    private static SKBitmap? ToBitmap(IntPtr handle)
    {
        if (GetObject(handle, Marshal.SizeOf<BitmapInfo>(), out var info) == 0 || info.Width <= 0) return null;
        int height = Math.Abs(info.Height);
        var bitmap = new SKBitmap(new SKImageInfo(info.Width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var header = new BitmapHeader
        {
            Size = Marshal.SizeOf<BitmapHeader>(), Width = info.Width, Height = -height, Planes = 1, BitCount = 32,
        };
        var dc = CreateCompatibleDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, handle, 0, (uint)height, bitmap.GetPixels(), ref header, 0) != 0) return bitmap;
            bitmap.Dispose();
            return null;
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    private const int IconOnly = 4;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int size, out BitmapInfo info);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr bits, ref BitmapHeader header, uint usage);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
}
