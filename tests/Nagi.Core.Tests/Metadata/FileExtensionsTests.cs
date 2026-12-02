using AwesomeAssertions;
using Nagi.Core.Metadata;
using Xunit;

namespace Nagi.Core.Tests.Metadata;

public class FileExtensionsTests
{
    [Fact]
    public void MusicFileExtensions_MatchesCaseInsensitively()
    {
        FileExtensions.MusicFileExtensions.Should().Contain(".AA");
    }
}
