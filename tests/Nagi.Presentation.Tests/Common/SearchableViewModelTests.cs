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
        var viewModel = new SearchViewModel();
        var firstSearch = viewModel.SearchAsync();
        Task? replacement = null;
        try
        {
            var firstToken = await viewModel.Searches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            viewModel.SearchTerm = "replacement";
            if (immediate)
                replacement = viewModel.SearchAsync();

            var replacementToken = await viewModel.Searches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            firstToken.IsCancellationRequested.Should().BeTrue();
            replacementToken.IsCancellationRequested.Should().BeFalse();

            viewModel.ResetState();

            replacementToken.IsCancellationRequested.Should().BeTrue();
            viewModel.SearchTerm.Should().Be("replacement");
        }
        finally
        {
            viewModel.ResetState();
            await firstSearch;
            if (replacement != null)
                await replacement;
        }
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
