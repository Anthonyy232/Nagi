using AwesomeAssertions;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Theme;
using Xunit;

namespace Nagi.Presentation.Tests.Lists;

public class GenreGradientsTests
{
    [Fact]
    public void For_PicksTheSameGradientInEveryRun()
    {
        GenreGradients.For("Rock").Should().Be((ArgbColor.FromRgb(168, 255, 120), ArgbColor.FromRgb(120, 255, 214)));
    }
}
