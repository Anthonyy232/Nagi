using Nagi.Core.Model;

namespace Nagi.Core.MusicServers;

internal abstract class MusicServerConnector
{
    public abstract bool SupportsApiKey { get; }

    public virtual string NormalizeAddress(string address) => MusicServerHttp.NormalizeAddress(address);

    public abstract Task<ServerSignIn> SignInAsync(HttpClient httpClient, MusicServer server, string secret);

    public abstract IMusicServerClient CreateClient(HttpClient httpClient, MusicServer server, string secret);
}

internal sealed record ServerSignIn(string ServerName, string UserName, string? UserId, string Secret);
