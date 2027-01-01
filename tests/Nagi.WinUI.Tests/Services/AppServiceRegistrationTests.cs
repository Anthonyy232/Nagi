using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nagi.Core.Platform;
using Nagi.WinUI.Controls;
using Nagi.WinUI.Pages;
using Nagi.WinUI.Popups;
using Nagi.WinUI.Services;
using NSubstitute;
using Xunit;

namespace Nagi.WinUI.Tests.Services;

public class AppServiceRegistrationTests
{
    private static ServiceProvider BuildProvider() =>
        new ServiceCollection().AddNagiApp(Substitute.For<IConfiguration>(), Substitute.For<IPathConfiguration>())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    [Theory]
    [InlineData(typeof(MainPage))]
    [InlineData(typeof(OnboardingPage))]
    [InlineData(typeof(MiniPlayerWindow))]
    [InlineData(typeof(TrayPopup))]
    public async Task ShellFactories_CanSupplyEveryConstructorDependency(Type shellType)
    {
        await using var provider = BuildProvider();
        var isService = provider.GetRequiredService<IServiceProviderIsService>();

        isService.IsService(typeof(Func<>).MakeGenericType(shellType)).Should().BeTrue();
        shellType.GetConstructors().Should().Contain(constructor =>
            constructor.GetParameters().All(parameter => parameter.HasDefaultValue || isService.IsService(parameter.ParameterType)));
    }

    public static TheoryData<Type> ViewModelPages => new(typeof(ViewModelPage).Assembly.GetTypes()
        .Where(type => type.IsSubclassOf(typeof(ViewModelPage)) && !type.IsAbstract));

    [Theory]
    [MemberData(nameof(ViewModelPages))]
    public async Task ViewModelPages_ViewModelIsRegistered(Type pageType)
    {
        await using var provider = BuildProvider();
        var viewModelType = pageType.GetProperty("ViewModel")!.PropertyType;

        provider.GetRequiredService<IServiceProviderIsService>().IsService(viewModelType).Should().BeTrue();
    }
}
