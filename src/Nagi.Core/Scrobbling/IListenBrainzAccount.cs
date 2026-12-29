namespace Nagi.Core.Scrobbling;

public readonly record struct ListenBrainzConnection(string BaseUrl, string Token, DateTime SinceUtc)
{
    public override string ToString() => BaseUrl;
}

public interface IListenBrainzAccount
{
    event Action? Changed;

    ListenBrainzConnection? Connection { get; }

    bool Connect(string token, string? serverUrl = null);

    void Disconnect();
}
