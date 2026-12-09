using Nagi.Presentation.Shell;
using System.Globalization;
using Windows.Globalization;
using Nagi.WinUI.Services.Implementations;

namespace Nagi.WinUI.Helpers;

public static class LanguageBootstrapper
{
    public static void Bootstrap()
    {
        try
        {
            var language = ShellSettings.Language.ReadFrom(new ApplicationDataSettingsStore());

            if (!string.IsNullOrEmpty(language))
            {
                ApplicationLanguages.PrimaryLanguageOverride = language;

                var culture = new CultureInfo(language);
                CultureInfo.CurrentUICulture = culture;
                CultureInfo.CurrentCulture = culture;
                CultureInfo.DefaultThreadCurrentUICulture = culture;
                CultureInfo.DefaultThreadCurrentCulture = culture;
            }
            else
            {
                ApplicationLanguages.PrimaryLanguageOverride = string.Empty;
            }
        }
        catch (Exception)
        {
        }
    }
}
