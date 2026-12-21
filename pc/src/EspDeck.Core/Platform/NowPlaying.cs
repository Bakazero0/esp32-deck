namespace EspDeck.Core.Platform;

/// <summary>Morceau ou vidéo en cours, tel que Windows l'affiche dans son panneau de lecture.</summary>
/// <param name="App">Programme qui joue (Spotify, navigateur…), tel que Windows le nomme.</param>
public sealed record NowPlaying(string Title, string Artist, string App, bool Playing);

/// <summary>Lecture en cours sur l'ordinateur.</summary>
public interface IMediaInfo
{
    /// <summary>Null si rien n'est en lecture ni en pause.</summary>
    Task<NowPlaying?> ReadAsync();
}
