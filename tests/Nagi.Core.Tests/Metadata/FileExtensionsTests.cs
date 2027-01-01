using AwesomeAssertions;
using Nagi.Core.Metadata;
using Xunit;

namespace Nagi.Core.Tests.Metadata;

public class FileExtensionsTests
{
    [Fact]
    public void Scan_RecognizesMixedCaseExtensions()
    {
        FileExtensions.IsMusicFile("track.Mp3").Should().BeTrue();
        FileExtensions.IsImageFile("cover.JpG").Should().BeTrue();
        FileExtensions.IsMusicFile("track.mp3.tmp").Should().BeFalse();
    }
}
