using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Audio.LibVlc;
using Nagi.Audio.Mpv;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Settings;
using NSubstitute;

namespace Nagi.Audio.Benchmarks;

internal sealed class PlayerHost : IDispatcherService, ISettingsStore, IAppInfoService, IDisposable
{
    private readonly BlockingCollection<Action> _events = [];
    private readonly Task _dispatcher;
    internal SettingsService Settings { get; }
    internal IAudioPlayer Player { get; }
    public IDictionary<string, object> Values { get; } = new ConcurrentDictionary<string, object>();
    public string? LastSeenVersion { get; set; }
    public bool IsStoreInstall => false;
    public bool HasThreadAccess => Task.CurrentId == _dispatcher.Id;

    internal PlayerHost(string engine)
    {
        Settings = new SettingsService(this, [], NullLogger<SettingsService>.Instance);
        Player = engine switch
        {
            "vlc" => new LibVlcAudioPlayerService(this, this, Settings, NullLogger<LibVlcAudioPlayerService>.Instance),
            "mpv" => new MpvAudioPlayer(this, this, Settings, NullLogger<MpvAudioPlayer>.Instance),
            _ => throw new ArgumentException("Expected vlc or mpv.", nameof(engine))
        };
        _dispatcher = Task.Factory.StartNew(() =>
        {
            foreach (var action in _events.GetConsumingEnumerable()) action();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal MusicPlaybackService QueueFor(params Song[] tracks)
    {
        var library = Substitute.For<ILibraryReader>();
        var servers = Substitute.For<IMusicServerService>();
        var listening = Substitute.For<IListeningService>();
        for (var i = 0; i < tracks.Length; i++)
        {
            var track = tracks[i];
            library.GetSongByIdAsync(track.Id).Returns(track);
            servers.GetStreamUriAsync(track).Returns((Uri?)null);
            listening.StartListenSessionAsync(track.Id, Arg.Any<PlaybackContext>()).Returns((long?)i + 1);
        }

        return new MusicPlaybackService(Settings, Substitute.For<IPlaybackStateStore>(), Player,
            Substitute.For<ISystemMediaControls>(), library, Substitute.For<ISmartPlaylistService>(), listening,
            Substitute.For<IMetadataService>(), Substitute.For<IFileSystemService>(), servers,
            NullLogger<MusicPlaybackService>.Instance);
    }

    public string GetAppName() => "Nagi";
    public string GetAppVersion() => "3.0.0";
    public Task<IReadOnlyList<string>> GetAvailableLanguagesAsync() => throw new NotSupportedException();
    public bool TryEnqueue(Action action) => _events.TryAdd(action);
    public Task EnqueueAsync(Func<Task> function) => throw new NotSupportedException();
    public Task<T> EnqueueAsync<T>(Func<T> function) => throw new NotSupportedException();

    public void Dispose()
    {
        Player.Dispose();
        _events.CompleteAdding();
        _dispatcher.GetAwaiter().GetResult();
        _events.Dispose();
    }
}
