namespace Nagi.Core.Scrobbling;

public interface IListenBrainzAccount
{
    event Action? Changed;

    string? Token { get; }

    bool Connect(string token);

    void Disconnect();
}
