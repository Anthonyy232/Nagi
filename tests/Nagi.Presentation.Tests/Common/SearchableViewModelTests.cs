using System.Threading.Channels;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Presentation.Common;
using Nagi.Presentation.Tests.Utils;
using Xunit;

namespace Nagi.Presentation.Tests.Common;

public class SearchableViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacingSearch_CancelsRunningQuery_AndResetCancelsReplacement(bool immediate)
    {
        using var viewModel = new SearchViewModel();
        var firstSearch = viewModel.SearchAsync();
        var firstToken = await viewModel.Searches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.SearchTerm = "replacement";
        var replacement = immediate ? viewModel.SearchAsync() : Task.CompletedTask;

        var replacementToken = await viewModel.Searches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        firstToken.IsCancellationRequested.Should().BeTrue();
        replacementToken.IsCancellationRequested.Should().BeFalse();

        viewModel.ResetState();

        replacementToken.IsCancellationRequested.Should().BeTrue();
        viewModel.SearchTerm.Should().Be("replacement");
        await Task.WhenAll(firstSearch, replacement).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Dispose_CancelsRunningSearch()
    {
        var viewModel = new SearchViewModel();
        var search = viewModel.SearchAsync();
        var token = await viewModel.Searches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        viewModel.Dispose();

        token.IsCancellationRequested.Should().BeTrue();
        await search.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class SearchViewModel() : SearchableViewModelBase(new ImmediateDispatcher(), NullLogger.Instance)
    {
        public Channel<CancellationToken> Searches { get; } = Channel.CreateUnbounded<CancellationToken>();

        protected override async Task ExecuteSearchAsync(CancellationToken token)
        {
            await Searches.Writer.WriteAsync(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
    }
}
