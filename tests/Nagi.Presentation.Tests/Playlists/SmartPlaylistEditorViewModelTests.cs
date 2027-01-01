using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Model;
using Nagi.Core.Playlists;
using Nagi.Presentation.Common;
using Nagi.Presentation.Playlists;
using Nagi.Presentation.Resources;
using Nagi.Presentation.Tests.Utils;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Presentation.Tests.Playlists;

public class SmartPlaylistEditorViewModelTests : IDisposable
{
    private readonly ISmartPlaylistService _service = Substitute.For<ISmartPlaylistService>();
    private readonly IFilePicker _filePicker = Substitute.For<IFilePicker>();
    private readonly FakeTimeProvider _time = new();
    private readonly SmartPlaylistEditorViewModel _viewModel;

    public SmartPlaylistEditorViewModelTests()
    {
        _viewModel = new SmartPlaylistEditorViewModel(_service, _filePicker, new ImmediateDispatcher(),
            NullLogger<SmartPlaylistEditorViewModel>.Instance, _time);
    }

    public void Dispose() => _viewModel.Dispose();

    [Fact]
    public void Initialize_LoadsAnExistingPlaylistInRuleOrder()
    {
        var editing = new SmartPlaylist
        {
            Name = "Long tracks",
            MatchAllRules = false,
            SortOrder = SongSortOrder.DurationDesc,
            CoverImageUri = @"C:\covers\long.png",
            Rules =
            {
                new SmartPlaylistRule { Field = SmartPlaylistField.Genre, Operator = SmartPlaylistOperator.Is, Value = "Jazz", Order = 1 },
                new SmartPlaylistRule { Field = SmartPlaylistField.Title, Operator = SmartPlaylistOperator.Contains, Value = "Live", Order = 0 }
            }
        };

        _viewModel.Initialize(editing);

        _viewModel.Name.Should().Be("Long tracks");
        _viewModel.MatchLogicIndex.Should().Be(1);
        _viewModel.SelectedSortOption.Order.Should().Be(SongSortOrder.DurationDesc);
        _viewModel.Rules.Select(r => r.SelectedField.Field).Should().Equal(SmartPlaylistField.Title, SmartPlaylistField.Genre);
        _viewModel.HasNoRules.Should().BeFalse();
    }

    [Fact]
    public async Task Save_KeepsTheTagsAndPinOfAnExistingPlaylist()
    {
        _service.UpdateSmartPlaylistAsync(Arg.Any<SmartPlaylist>()).Returns(call => call.Arg<SmartPlaylist>());
        _viewModel.Initialize(new SmartPlaylist
        {
            Name = "Calm",
            SortOrder = SongSortOrder.TagAsc,
            SortTag = "ENERGY",
            IsPinned = true,
            Rules = { new SmartPlaylistRule { Field = SmartPlaylistField.Tag, TagName = "MOOD", Operator = SmartPlaylistOperator.Is, Value = "Calm" } }
        });

        (await _viewModel.SaveAsync()).Should().Be(SmartPlaylistSaveResult.Saved);

        var saved = _viewModel.ResultPlaylist!;
        (saved.SortOrder, saved.SortTag, saved.IsPinned).Should().Be((SongSortOrder.TagAsc, "ENERGY", true));
        saved.Rules.Single().TagName.Should().Be("MOOD");
    }

    [Fact]
    public async Task Save_WithoutANameStaysOpenAndSavesNothing()
    {
        _viewModel.Initialize(null);
        _viewModel.Name = "   ";

        var result = await _viewModel.SaveAsync();

        result.Should().Be(SmartPlaylistSaveResult.NameMissing);
        await _service.DidNotReceiveWithAnyArgs().CreateSmartPlaylistAsync(default!);
    }

    [Fact]
    public async Task Save_NewPlaylistCreatesItWithRulesInDisplayOrder()
    {
        _service.CreateSmartPlaylistAsync(Arg.Any<SmartPlaylist>()).Returns(call => call.Arg<SmartPlaylist>());
        _viewModel.Initialize(null);
        _viewModel.Name = "Favourites";
        _viewModel.AddRuleCommand.Execute(null);
        _viewModel.AddRuleCommand.Execute(null);
        _viewModel.Rules[1].SelectedField = _viewModel.Rules[1].AvailableFields.Single(f => f.Field == SmartPlaylistField.Album);

        var result = await _viewModel.SaveAsync();

        result.Should().Be(SmartPlaylistSaveResult.Saved);
        _viewModel.ResultPlaylist!.Name.Should().Be("Favourites");
        _viewModel.ResultPlaylist.Rules.Select(r => r.Field).Should().Equal(SmartPlaylistField.Title, SmartPlaylistField.Album);
        await _service.DidNotReceiveWithAnyArgs().UpdateSmartPlaylistAsync(default!);
    }

    [Fact]
    public async Task Save_ExistingPlaylistUpdatesItUnderTheSameId()
    {
        var editing = new SmartPlaylist { Name = "Old" };
        _service.UpdateSmartPlaylistAsync(Arg.Any<SmartPlaylist>()).Returns(call => call.Arg<SmartPlaylist>());
        _viewModel.Initialize(editing);
        _viewModel.Name = "New";

        var result = await _viewModel.SaveAsync();

        result.Should().Be(SmartPlaylistSaveResult.Saved);
        await _service.Received(1).UpdateSmartPlaylistAsync(Arg.Is<SmartPlaylist>(p => p.Id == editing.Id && p.Name == "New"));
    }

    [Fact]
    public async Task Save_DuplicateNameIsReportedAndKeepsTheEditorOpen()
    {
        _service.CreateSmartPlaylistAsync(Arg.Any<SmartPlaylist>())
            .ThrowsAsync(new PlaylistNameTakenException("Taken"));
        _viewModel.Initialize(null);
        _viewModel.Name = "Taken";

        var result = await _viewModel.SaveAsync();

        result.Should().Be(SmartPlaylistSaveResult.DuplicateName);
        _viewModel.MatchCountText.Should().Be(Strings.SmartPlaylist_Error_DuplicateName);
    }

    [Fact]
    public async Task EditingRules_RecountsMatchesAfterTheDebounce()
    {
        _service.GetMatchingSongCountAsync(Arg.Any<SmartPlaylist>(), Arg.Any<CancellationToken>()).Returns(7);
        _viewModel.Initialize(new SmartPlaylist { Name = "Mix" });
        _time.Advance(TimeSpan.FromMilliseconds(300));
        await _viewModel.PendingMatchCount.WaitAsync(TimeSpan.FromSeconds(5));
        _service.ClearReceivedCalls();

        _viewModel.AddRuleCommand.Execute(null);
        _time.Advance(TimeSpan.FromMilliseconds(300));

        await _viewModel.PendingMatchCount.WaitAsync(TimeSpan.FromSeconds(5));
        await _service.Received(1).GetMatchingSongCountAsync(Arg.Is<SmartPlaylist>(p => p.Rules.Count == 1),
            token: Arg.Any<CancellationToken>());
        _viewModel.MatchCountText.Should().Be(ResourceFormatter.Format(Strings.SmartPlaylist_Status_MatchCountFormat, 7));
    }
}
