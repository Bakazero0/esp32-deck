using SkiaSharp;

namespace EspDeck.Core.Platform;

/// <summary>Application installée. <paramref name="Path"/> et <paramref name="Arguments"/> servent à la lancer.</summary>
public sealed record InstalledApp(string Name, string Path, string? Arguments, string ShellPath);

/// <summary>Applications installées, propre à chaque système d'exploitation.</summary>
public interface IAppCatalog
{
    Task<IReadOnlyList<InstalledApp>> ListAsync();

    /// <summary>Lit les icônes une par une ; null pour une icône illisible.</summary>
    Task LoadIconsAsync(IEnumerable<InstalledApp> apps, int size, Action<InstalledApp, SKBitmap?> onIcon, CancellationToken ct);
}
