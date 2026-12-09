namespace Nagi.Core.Lyrics.Romanization;

public interface IRomanizationProvider
{
    string EngineId { get; }

    string RulesFileName { get; }

    bool Supports(string text);

    object ParseRules(string json);

    string Romanize(string text, object rules);
}
