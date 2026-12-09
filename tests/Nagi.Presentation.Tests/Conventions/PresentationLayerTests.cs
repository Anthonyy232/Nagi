using System.Reflection;
using AwesomeAssertions;
using Nagi.Presentation.Lists;
using Xunit;

namespace Nagi.Presentation.Tests.Conventions;

public class PresentationLayerTests
{
    private static readonly string[] UiFrameworkPrefixes =
        ["Microsoft.UI", "Microsoft.WinUI", "Microsoft.WindowsAppSDK", "Microsoft.Windows.SDK.NET", "WinRT.Runtime", "PresentationFramework", "System.Windows.Forms", "Avalonia", "Microsoft.Maui"];

    [Fact]
    public void Presentation_ReferencesNoUiFramework_SoEveryPlatformHeadCanShareIt()
    {
        var references = ReferenceClosure(typeof(PlaylistSongListViewModel).Assembly);

        references.Where(name => UiFrameworkPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .Should().BeEmpty();
    }

    private static HashSet<string> ReferenceClosure(Assembly root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<AssemblyName>(root.GetReferencedAssemblies());
        while (pending.TryPop(out var name))
        {
            if (!seen.Add(name.Name!)) continue;
            Assembly assembly;
            try
            {
                assembly = Assembly.Load(name);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            foreach (var reference in assembly.GetReferencedAssemblies()) pending.Push(reference);
        }
        return seen;
    }
}
