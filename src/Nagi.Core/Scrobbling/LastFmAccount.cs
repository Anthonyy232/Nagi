using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public enum LastFmSignInResult
{
    Connected,
    Cancelled,
    Failed,
    NotSaved
}

public interface ILastFmAccount
{
    event Action? Changed;
    string? UserName { get; }
    Task<LastFmSignInResult> SignInAsync(Func<Uri, Task<bool>> approve, CancellationToken cancellationToken);
    void Disconnect();
}

internal sealed class LastFmAccount(
    LastFmClient client,
    ICredentialLockerService credentials,
    SettingsService settings,
    TimeProvider? timeProvider = null) : ILastFmAccount
{
    private const string Resource = "LastFm";

    public event Action? Changed;

    public string? UserName => Session?.Identity;

    internal ScrobblingCredential? Session => ScrobblingCredential.Read(credentials, Resource);

    public async Task<LastFmSignInResult> SignInAsync(Func<Uri, Task<bool>> approve, CancellationToken cancellationToken)
    {
        var start = await client.BeginAsync(cancellationToken);
        if (start is null) return LastFmSignInResult.Failed;
        cancellationToken.ThrowIfCancellationRequested();
        if (!await approve(start.Value.Page)) return LastFmSignInResult.Cancelled;
        var session = await client.FinishAsync(start.Value.Token, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (session is null) return LastFmSignInResult.Failed;

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var credential = new ScrobblingCredential(session.Value.Name, session.Value.Key, now);
        DisableSharing();
        if (!credential.Save(credentials, Resource))
            return LastFmSignInResult.NotSaved;
        Changed?.Invoke();
        return LastFmSignInResult.Connected;
    }

    internal void Expire(ScrobblingCredential session)
    {
        if (Session == session) Disconnect();
    }

    public void Disconnect()
    {
        DisableSharing();
        credentials.RemoveCredential(Resource);
        Changed?.Invoke();
    }

    private void DisableSharing()
    {
        settings.Set(ScrobblingSettings.LastFmEnabledSinceUtc, null);
        settings.Set(ScrobblingSettings.LastFmNowPlaying, false);
    }
}
