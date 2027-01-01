using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Presentation.Tests.MusicServers;

public sealed class MusicServerPromptsTests : IDisposable
{
    private readonly IMusicServerService _musicServers = Substitute.For<IMusicServerService>();
    private readonly ILibraryNotifier _libraryNotifier = Substitute.For<ILibraryNotifier>();
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly IUIService _ui = Substitute.For<IUIService>();
    private readonly MusicServerPrompts _prompts;

    public MusicServerPromptsTests()
    {
        _prompts = new MusicServerPrompts(_musicServers, _libraryNotifier, _playback, _ui, new ImmediateDispatcher(),
            NullLogger<MusicServerPrompts>.Instance);
        _prompts.Start();
    }

    public void Dispose() => _prompts.Dispose();

    [Fact]
    public async Task ServerSongFailed_SavedSignInRejected_OffersToSignInAgain()
    {
        var song = AddServerSong();
        _musicServers.CheckSongAsync(song).ThrowsAsync(new MusicServerException(MusicServerError.SignInFailed, "rejected"));
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>())
            .Returns(true);

        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);

        await _ui.Received(1).ShowConfirmationDialogAsync(Arg.Any<string>(),
            string.Format(Strings.MusicServer_Error_SavedSignIn_Format, "Living Room"), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>());
        await _ui.Received(1).ShowMusicServerSignInDialogAsync(song.FolderId);
    }

    [Fact]
    public async Task ServerSongFailed_SongGoneFromTheServer_SaysSo()
    {
        var song = AddServerSong();
        _musicServers.CheckSongAsync(song).ThrowsAsync(new MusicServerException(MusicServerError.NotFound, "gone"));

        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);

        await _ui.Received(1).ShowMessageDialogAsync(Strings.Generic_Error,
            string.Format(Strings.Player_ServerSongGone_Format, "Breakwater", "Living Room"));
    }

    [Fact]
    public async Task ServerSongFailed_ServerLooksFine_SaysTheSongCouldntPlay()
    {
        var song = AddServerSong();

        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);

        await _ui.Received(1).ShowMessageDialogAsync(Strings.Generic_Error,
            string.Format(Strings.Player_ServerSongFailed_Format, "Breakwater", "Living Room"));
    }

    [Fact]
    public async Task ServerSongFailed_AgainWhileItsMessageIsOpen_ShowsOneMessage()
    {
        var song = AddServerSong();
        var messageOpen = new TaskCompletionSource();
        _ui.ShowMessageDialogAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(messageOpen.Task, Task.CompletedTask);

        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);
        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);
        await _ui.ReceivedWithAnyArgs(1).ShowMessageDialogAsync(default!, default!);

        messageOpen.SetResult();
        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);
        await _ui.ReceivedWithAnyArgs(2).ShowMessageDialogAsync(default!, default!);
    }

    [Fact]
    public async Task SignInRejectedDuringASync_IsOfferedOncePerRun()
    {
        var folderId = AddServerSong().FolderId;

        _musicServers.SignInRejected += Raise.Event<Action<Guid>>(folderId);
        _musicServers.SignInRejected += Raise.Event<Action<Guid>>(folderId);

        await _ui.Received(1).ShowConfirmationDialogAsync(Arg.Any<string>(),
            string.Format(Strings.MusicServer_Error_SavedSignIn_Format, "Living Room"), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>());
    }

    [Theory]
    [InlineData(LibraryChangeKind.RootRemoved)]
    [InlineData(LibraryChangeKind.LibraryCleared)]
    public async Task SignInRejected_ServerRemovedDuringLookup_SkipsTheStalePrompt(LibraryChangeKind kind)
    {
        var server = AddServer();
        var folderId = server.FolderId;
        _musicServers.GetServerAsync(folderId).Returns(_ =>
        {
            var change = new LibraryChange(kind, kind == LibraryChangeKind.RootRemoved ? folderId : null);
            _libraryNotifier.Changed += Raise.Event<EventHandler<LibraryChange>>(_libraryNotifier, change);
            return server;
        });

        _musicServers.SignInRejected += Raise.Event<Action<Guid>>(folderId);

        await _ui.DidNotReceiveWithAnyArgs().ShowConfirmationDialogAsync(default!, default!);
    }

    [Fact]
    public async Task SignInRejected_FailedServerLookup_DoesNotSuppressTheNextOffer()
    {
        var server = AddServer();
        var folderId = server.FolderId;
        _musicServers.GetServerAsync(folderId).Returns(Task.FromException<MusicServer?>(new IOException()),
            Task.FromResult<MusicServer?>(server));

        _musicServers.SignInRejected += Raise.Event<Action<Guid>>(folderId);
        _musicServers.SignInRejected += Raise.Event<Action<Guid>>(folderId);

        await _ui.ReceivedWithAnyArgs(1).ShowConfirmationDialogAsync(default!, default!);
    }

    [Fact]
    public async Task SignInRejectedWhileASongMessageIsOpen_IsStillOffered()
    {
        var song = AddServerSong();
        var messageOpen = new TaskCompletionSource();
        _ui.ShowMessageDialogAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(messageOpen.Task);
        var offered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.ShowConfirmationDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<bool>())
            .Returns(_ =>
            {
                offered.TrySetResult();
                return false;
            });

        _playback.ServerSongFailed += Raise.Event<Action<Song>>(song);
        _musicServers.SignInRejected += Raise.Event<Action<Guid>>(song.FolderId);

        await offered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        messageOpen.SetResult();
    }

    private Song AddServerSong() => new() { Title = "Breakwater", FolderId = AddServer().FolderId, RemoteId = "s1" };

    private MusicServer AddServer()
    {
        var folder = new Folder { Name = "Living Room", Path = "nagi-server:0123" };
        var server = new MusicServer { FolderId = folder.Id, Folder = folder };
        _musicServers.GetServerAsync(folder.Id).Returns(server);
        return server;
    }
}
