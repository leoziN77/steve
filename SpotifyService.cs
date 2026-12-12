using System.IO;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace Steve;

internal sealed record Track(string Title, string Artist, bool Playing, bool Toggle, bool Next, bool Previous, BitmapSource? Cover);

internal sealed class SpotifyService
{
    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private (string Source, string Title, string Artist, string Album)? lastTrack;
    private BitmapSource? art;
    private DateTimeOffset retryArtAfter;

    public async Task<Track?> ReadAsync()
    {
        manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        var session = FindSession();
        if (session is null)
        {
            lastTrack = null;
            art = null;
            return null;
        }

        var info = session.GetPlaybackInfo();
        var properties = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        if (properties is null || string.IsNullOrWhiteSpace(properties.Title))
            return null;

        var key = (session.SourceAppUserModelId, properties.Title, properties.Artist, properties.AlbumTitle);
        if (lastTrack != key || art is null && DateTimeOffset.UtcNow >= retryArtAfter)
        {
            art = await ReadCoverAsync(properties);
            lastTrack = key;
            retryArtAfter = DateTimeOffset.UtcNow.AddSeconds(8);
        }

        return new Track(properties.Title, properties.Artist,
            info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            info.Controls.IsPlayPauseToggleEnabled || info.Controls.IsPlayEnabled || info.Controls.IsPauseEnabled,
            info.Controls.IsNextEnabled, info.Controls.IsPreviousEnabled, art);
    }

    public async Task<bool> ControlAsync(string action)
    {
        var session = FindSession();
        if (session is null)
            return false;

        var info = session.GetPlaybackInfo();
        var operation = action switch
        {
            "previous" => session.TrySkipPreviousAsync(),
            "next" => session.TrySkipNextAsync(),
            _ when info.Controls.IsPlayPauseToggleEnabled => session.TryTogglePlayPauseAsync(),
            _ when info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => session.TryPauseAsync(),
            _ => session.TryPlayAsync()
        };
        return await operation.AsTask().WaitAsync(TimeSpan.FromSeconds(4));
    }

    private GlobalSystemMediaTransportControlsSession? FindSession() => manager?.GetSessions()
        .Where(session => session.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(session => session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
        .FirstOrDefault();

    private static async Task<BitmapSource?> ReadCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties properties)
    {
        if (properties.Thumbnail is null)
            return null;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var random = await properties.Thumbnail.OpenReadAsync().AsTask(timeout.Token);
            if (random.Size > 8_000_000)
                return null;

            using var input = random.AsStreamForRead();
            using var memory = new MemoryStream();
            await input.CopyToAsync(memory, timeout.Token);
            memory.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 192;
            bitmap.StreamSource = memory;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
