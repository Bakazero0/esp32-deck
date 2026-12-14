using Avalonia;
using Avalonia.Controls;
using EspDeck.Core.Platform;
using Velopack;

namespace EspDeck.App;

internal static class Program
{
    public static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // D'abord : l'installateur relance l'application avec ses propres arguments, et elle s'arrête ici
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
            velopack.OnBeforeUninstallFastCallback(_ => PlatformServices.CreateAutoStart()?.Set(false));
        velopack.Run();

        Instance = SingleInstance.TryAcquire();
        if (Instance is null) return;
        using (Instance)
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
