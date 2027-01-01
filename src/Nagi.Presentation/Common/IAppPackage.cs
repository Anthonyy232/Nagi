namespace Nagi.Presentation.Common;

public interface IAppPackage
{
    SupportLink? StoreReview { get; }
    Task<IReadOnlyList<string>> GetAvailableLanguagesAsync();
}

public sealed record SupportLink(Uri Page, string Message, string ActionText);
