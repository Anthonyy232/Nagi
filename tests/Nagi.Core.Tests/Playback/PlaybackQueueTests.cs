using AwesomeAssertions;
using CsCheck;
using Nagi.Core.Playback;
using Xunit;

namespace Nagi.Core.Tests.Playback;

public class PlaybackQueueTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid();

    private static PlaybackQueue Create(Guid? current, params Guid[] order)
    {
        var queue = new PlaybackQueue();
        queue.Replace([.. order], shuffle: false, current);
        return queue;
    }

    private enum Edit { Add, Remove, Move, PlayNext, Select, Restore }

    [Fact]
    public void ShuffledEdits_KeepPositionsAndUpcomingSnapshotsConsistent()
    {
        var song = Gen.OneOf(A, B, C, D, Guid.Empty);
        Gen.Select(Gen.Enum<Edit>(), song, song).Array[1, 60].Sample(steps =>
        {
            HashSet<Guid> expected = [A, B, C];
            var queue = new PlaybackQueue();
            queue.Replace([A, B, C], shuffle: true, startId: B, shuffledOrder: [B, C, A]);
            foreach (var (operation, id, target) in steps)
            {
                var snapshot = queue.Upcoming(wrap: true);
                var before = snapshot.ToArray();
                switch (operation)
                {
                    case Edit.Add:
                        queue.Add([id, id]);
                        break;
                    case Edit.Remove:
                        queue.Remove(id);
                        break;
                    case Edit.Move:
                        queue.Move(id, target);
                        break;
                    case Edit.PlayNext:
                        queue.MoveAfterCurrent([id, target, id]);
                        break;
                    case Edit.Select:
                        queue.SetCurrent(queue.Order.Contains(id) ? id : null);
                        break;
                    case Edit.Restore:
                        var state = new PlaybackState
                        {
                            PlaybackQueueTrackIds = [.. queue.Order],
                            ShuffledQueueTrackIds = [.. queue.PlayOrder],
                            PositionId = queue.CurrentId
                        };
                        queue = new PlaybackQueue();
                        queue.Restore(state, state.PlaybackQueueTrackIds.ToHashSet(), shuffle: true);
                        break;
                }

                if (operation is Edit.Add or Edit.PlayNext)
                {
                    if (id != Guid.Empty) expected.Add(id);
                    if (operation == Edit.PlayNext && target != Guid.Empty) expected.Add(target);
                }
                else if (operation == Edit.Remove)
                {
                    expected.Remove(id);
                }

                Assert.Equal(before, snapshot.AsSpan());
                var order = queue.PlayOrder;
                Assert.Equal(expected.Count, queue.Order.Count);
                Assert.True(expected.SetEquals(queue.Order));
                Assert.Equal(expected.Count, order.Count);
                Assert.True(expected.SetEquals(order));
                if (queue.CurrentId is { } playing) Assert.Contains(playing, expected);
                for (var i = 0; i < order.Count; i++) Assert.Equal(i, queue.PositionOf(order[i]));
                var start = queue.CurrentId is { } current ? order.IndexOf(current) : 0;
                Assert.Equal(order.Skip(start).Concat(order.Take(start)), queue.Upcoming(wrap: true));
            }
        }, iter: 1000, threads: 1);
    }

    [Fact]
    public void Restore_PreservesTheCursorInsideTheSurvivingShuffle()
    {
        var queue = new PlaybackQueue();
        var state = new PlaybackState
        {
            PlaybackQueueTrackIds = [A, B, C, D],
            ShuffledQueueTrackIds = [C, B, A, D],
            PositionId = A
        };

        queue.Restore(state, new HashSet<Guid> { A, C, D }, shuffle: true).Should().Be(A);

        queue.Order.Should().Equal(A, C, D);
        queue.PlayOrder.Should().Equal(C, A, D);
        queue.CurrentPosition.Should().Be(1);
    }

    [Theory]
    [InlineData(0, 2, new[] { 1, 0, 2, 3 })]
    [InlineData(3, 0, new[] { 3, 0, 1, 2 })]
    [InlineData(0, -1, new[] { 1, 2, 3, 0 })]
    public void Move_PlacesTheSongBeforeTheTarget(int song, int before, int[] expected)
    {
        Guid[] ids = [A, B, C, D];
        var queue = Create(null, ids);

        var moved = queue.Move(ids[song], before < 0 ? null : ids[before]);

        moved.Should().BeTrue();
        queue.PlayOrder.Should().Equal(expected.Select(i => ids[i]));
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public void Move_IntoItsOwnPositionIsANoOp()
    {
        var queue = Create(null, A, B, C);

        queue.Move(A, B).Should().BeFalse();
        queue.PlayOrder.Should().Equal(A, B, C);
    }

    [Fact]
    public void Move_WhileShuffled_ReordersOnlyThePlayOrder()
    {
        var queue = new PlaybackQueue();
        queue.Replace([A, B, C], shuffle: true, startId: null, shuffledOrder: [C, A, B]);

        queue.Move(B, A);

        queue.PlayOrder.Should().Equal(C, B, A);
        queue.Order.Should().Equal(A, B, C);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2);
    }

    [Fact]
    public void MoveAfterCurrent_InsertsAfterTheCurrentSongInTheGivenOrder()
    {
        var queue = Create(C, A, B, C, D);

        queue.MoveAfterCurrent([D, A, C]);

        queue.PlayOrder.Should().Equal(B, C, D, A);
        queue.CurrentId.Should().Be(C);
    }

    [Fact]
    public void MoveAfterCurrent_WhileShuffled_MergesNewAndExistingSongsIntoBothOrders()
    {
        var queue = new PlaybackQueue();
        var e = Guid.NewGuid();
        var f = Guid.NewGuid();
        var added = Guid.NewGuid();
        queue.Replace([A, B, C, D, e, f], shuffle: true, startId: null, shuffledOrder: [D, B, C, f, A, e]);
        queue.SetCurrent(C);
        var previous = queue.Upcoming(false);
        Guid[] selection = [e, Guid.Empty, B, added, e, C, A];

        queue.MoveAfterCurrent(selection).Should().BeTrue();
        queue.MoveAfterCurrent(selection).Should().BeFalse();

        previous.Should().Equal(C, f, A, e);
        queue.PlayOrder.Should().Equal(D, C, e, B, added, A, f);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2, 3, 4, 5, 6);
        queue.Upcoming(false).Should().Equal(C, e, B, added, A, f);
        queue.SetShuffled(false);
        queue.PlayOrder.Should().Equal(C, e, B, added, A, D, f);
        queue.CurrentPosition.Should().Be(0);
    }

    [Fact]
    public void MoveAfterCurrent_WhenAlreadyNextInShuffle_StillUpdatesTheOriginalOrder()
    {
        var queue = new PlaybackQueue();
        queue.Replace([A, B, C, D], shuffle: true, startId: null, shuffledOrder: [D, C, B, A]);
        queue.SetCurrent(C);

        queue.MoveAfterCurrent([B]).Should().BeTrue();

        queue.PlayOrder.Should().Equal(D, C, B, A);
        queue.Order.Should().Equal(A, C, B, D);
        queue.MoveAfterCurrent([B]).Should().BeFalse();
    }

    [Fact]
    public void Add_WhileShuffled_AppendsOnlyNewSongsToBothOrders()
    {
        var queue = new PlaybackQueue();
        queue.Replace([A, B], shuffle: true, startId: null, shuffledOrder: [B, A]);

        queue.Add([A, C, D]).Should().BeTrue();

        queue.Order.Should().Equal(A, B, C, D);
        queue.PlayOrder.Take(2).Should().Equal(B, A);
        queue.PlayOrder.Should().BeEquivalentTo([A, B, C, D]);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public void Remove_TheCurrentSong_MovesToTheNextRemainingSong()
    {
        var queue = Create(B, A, B, C, D);

        queue.Remove(B);
        queue.Remove(C);

        queue.PlayOrder.Should().Equal(A, D);
        queue.CurrentId.Should().Be(D);
        queue.CurrentPosition.Should().Be(1);

        queue.Remove(D);
        queue.CurrentId.Should().Be(A);
        queue.Remove(A);
        queue.CurrentId.Should().BeNull();
    }

    [Fact]
    public void Replace_WhileShuffling_PlaysTheChosenSongFirst()
    {
        var queue = new PlaybackQueue();

        queue.Replace([A, B, C, D], shuffle: true, startId: C);

        queue.PlayOrder[0].Should().Be(C);
        queue.CurrentId.Should().Be(C);
        queue.Order.Should().Equal(A, B, C, D);
    }

    [Theory]
    [InlineData(2, true, false, -1)]
    [InlineData(2, true, true, 0)]
    [InlineData(0, false, true, 2)]
    [InlineData(1, true, false, 2)]
    public void GetAdjacent_FollowsPlayOrderAndWrapsOnlyWhenAsked(int from, bool forward, bool wrap, int expected)
    {
        Guid[] ids = [A, B, C];
        var queue = Create(ids[from], ids);

        queue.GetAdjacent(forward, wrap).Should().Be(expected < 0 ? null : ids[expected]);
    }

    [Fact]
    public void GetAdjacent_FollowsTheShuffledOrder()
    {
        var queue = new PlaybackQueue();
        queue.Replace([A, B, C], shuffle: true, startId: null, shuffledOrder: [C, A, B]);

        queue.GetAdjacent(forward: true, wrap: false).Should().Be(A);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, 0)]
    public void FindFromCurrent_SkipsUnmatchedSongsAndWrapsOnlyWhenAsked(bool wrap, int? expectedIndex)
    {
        Guid[] ids = [A, B, C, D];
        var queue = Create(B, ids);
        var removed = new HashSet<Guid> { B, C, D };

        var next = queue.FindFromCurrent(id => !removed.Contains(id), wrap);

        next.Should().Be(expectedIndex is null ? null : ids[expectedIndex.Value]);
    }

    [Theory]
    [InlineData(false, new[] { 2, 3 })]
    [InlineData(true, new[] { 2, 3, 0, 1 })]
    public void Upcoming_StartsAtTheCurrentSong(bool wrap, int[] expected)
    {
        Guid[] ids = [A, B, C, D];
        var queue = Create(C, ids);

        queue.Upcoming(wrap).Should().Equal(expected.Select(i => ids[i]));
    }

    [Fact]
    public void Upcoming_RepeatAllReusesTheSnapshotUntilAnEditAndCanSwitchBackToLinearOrder()
    {
        var queue = Create(B, A, B, C, D);
        var atB = queue.Upcoming(true);
        queue.SetCurrent(C);
        var atC = queue.Upcoming(true);
        queue.SetCurrent(D);
        var atD = queue.Upcoming(true);
        atD.Array.Should().BeSameAs(atC.Array);
        atD.Should().Equal(D, A, B, C);
        queue.Upcoming(false).Should().Equal(D);
        queue.SetCurrent(A);
        queue.Upcoming(true).Should().Equal(A, B, C, D);

        queue.Remove(C);
        queue.SetCurrent(B);
        var beforeTailRemoval = queue.Upcoming(true);
        queue.Remove(D);
        queue.Upcoming(true).Should().Equal(B, A);
        beforeTailRemoval.Should().Equal(B, D, A);
        atB.Should().Equal(B, C, D, A);
        atD.Should().Equal(D, A, B, C);
    }

    [Fact]
    public void Upcoming_SnapshotsRemainStableAcrossAdvancesAndEdits()
    {
        var queue = Create(B, A, B, C, D);
        var atB = queue.Upcoming(false);
        queue.SetCurrent(C);
        var atC = queue.Upcoming(false);
        atC.Should().Equal(C, D);
        queue.SetCurrent(A);
        queue.Upcoming(false).Should().Equal(A, B, C, D);
        queue.Move(D, B);
        queue.Upcoming(false).Should().Equal(A, D, B, C);
        queue.Remove(C);
        queue.Upcoming(false).Should().Equal(A, D, B);
        queue.Add([C]);
        queue.Upcoming(false).Should().Equal(A, D, B, C);
        queue.Clear();
        queue.Upcoming(false).Should().BeEmpty();
        atB.Should().Equal(B, C, D);
        atC.Should().Equal(C, D);
    }

    [Fact]
    public void ShrinkingALargeShuffledQueue_PreservesPositionsAndAllowsNewEdits()
    {
        var ids = Enumerable.Range(0, 5000).Select(_ => Guid.NewGuid()).ToArray();
        var queue = new PlaybackQueue();
        queue.Replace(ids, true, null, ids.Reverse().ToArray());
        for (var i = ids.Length - 1; i >= 3; i--) queue.Remove(ids[i]);
        queue.Order.Should().Equal(ids.Take(3));
        queue.PlayOrder.Should().Equal(ids.Take(3).Reverse());
        queue.CurrentId.Should().Be(ids[2]);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2);

        queue.Replace(ids, false, null);
        queue.Replace([A], false, null);
        queue.Add([B, C]);
        queue.Move(C, B).Should().BeTrue();
        queue.Upcoming(false).Should().Equal(A, C, B);
    }

    [Fact]
    public void Remove_WhileShuffled_ReindexesOnlyTheRemainingPlayOrder()
    {
        var queue = new PlaybackQueue();
        queue.Replace([A, B, C, D], true, null, [C, A, D, B]);
        queue.Remove(A);
        queue.PlayOrder.Should().Equal(C, D, B);
        queue.Order.Should().Equal(B, C, D);
        queue.PositionOf(A).Should().Be(-1);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2);
        var shuffled = queue.Upcoming(false);
        queue.SetShuffled(false);
        shuffled.Should().Equal(C, D, B);
        queue.PlayOrder.Should().Equal(B, C, D);
        queue.CurrentId.Should().Be(C);
        queue.Upcoming(false).Should().Equal(C, D);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2);
    }

    [Fact]
    public void MoveAfterCurrent_AQueuedSongMovesFromEitherSideOfThePlayingSong()
    {
        var queue = Create(C, A, B, C, D);
        queue.MoveAfterCurrent([A]);
        queue.PlayOrder.Should().Equal(B, C, A, D);
        queue.MoveAfterCurrent([D]);
        queue.PlayOrder.Should().Equal(B, C, D, A);
        queue.PlayOrder.Select(queue.PositionOf).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public void Order_ReplacingTheQueueLeavesEarlierViewsOnTheOldList()
    {
        var queue = Create(null, A, B);
        var before = queue.Order;

        queue.Replace([C], shuffle: false, startId: null);

        before.Should().Equal(A, B);
        queue.Order.Should().Equal(C);
    }
}
