namespace Nagi.Core.Platform;

public interface ISettingsStore
{
    IDictionary<string, object> Values { get; }
    string? LastSeenVersion { get; set; }
}
