using BenchmarkDotNet.Running;
using Nagi.Benchmarks.Helpers;

namespace Nagi.Benchmarks;

public class Program
{
    public static int Main(string[] args)
    {
        var seeds = Directory.CreateTempSubdirectory("NagiBenchmarkSeeds-");
        try
        {
            Environment.SetEnvironmentVariable(LibraryBenchmarkFixture.SeedDirectoryVariable, seeds.FullName);
            var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
            return summaries.Any(summary =>
                summary.HasCriticalValidationErrors || summary.Reports.Length == 0 ||
                summary.Reports.Any(report => !report.Success || report.ResultStatistics is null)) ? 1 : 0;
        }
        finally
        {
            seeds.Delete(recursive: true);
        }
    }
}
