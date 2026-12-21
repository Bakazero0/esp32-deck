#if WINDOWS
using System.Runtime.Versioning;
using Windows.Media.Control;

namespace EspDeck.Core.Platform;

/// <summary>Session de lecture que Windows considère comme active (celle de ses touches multimédia).</summary>
[SupportedOSPlatform("windows10.0.17763.0")]
public sealed class WindowsMediaInfo : IMediaInfo
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public async Task<NowPlaying?> ReadAsync()
    {
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var session = _manager.GetCurrentSession();
        if (session is null) return null;
        var properties = await session.TryGetMediaPropertiesAsync();
        var status = session.GetPlaybackInfo()?.PlaybackStatus;
        if (properties is null || string.IsNullOrWhiteSpace(properties.Title)) return null;
        if (status is not (GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                        or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)) return null;
        return new NowPlaying(properties.Title.Trim(), properties.Artist?.Trim() ?? "", session.SourceAppUserModelId ?? "",
                              status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
    }
}
#endif
