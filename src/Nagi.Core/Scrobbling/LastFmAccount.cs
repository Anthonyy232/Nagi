using System.Globalization;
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

    public string? UserName => Session?.Name;

    internal (string Name, string Key, DateTime Since)? Session
    {
        get
        {
            if (credentials.RetrieveCredential(Resource) is not { UserName: { } name, Password: { Length: > 0 } key } ||
                name.Split('|', 2) is not [var timestamp, { Length: > 0 } user] ||
                !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                ticks <= 0 || ticks > DateTime.MaxValue.Ticks)
                return null;
            return (user, key, new DateTime(ticks, DateTimeKind.Utc));
        }
    }

    public async Task<LastFmSignInResult> SignInAsync(Func<Uri, Task<bool>> approve, CancellationToken cancellationToken)
    {
        var start = await client.BeginAsync(cancellationToken);
        if (start is null) return LastFmSignInResult.Failed;
        cancellationToken.ThrowIfCancellationRequested();
        if (!await approve(start.Value.Page)) return LastFmSignInResult.Cancelled;
        var session = await client.FinishAsync(start.Value.Token, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (session is null) return LastFmSignInResult.Failed;

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        DisableSharing();
        if (!credentials.SaveCredential(Resource, FormattableString.Invariant($"{now.UtcTicks}|{session.Value.Name}"), session.Value.Key))
            return LastFmSignInResult.NotSaved;
        Changed?.Invoke();
        return LastFmSignInResult.Connected;
    }

    internal void Expire(string key)
    {
        if (Session?.Key == key) Disconnect();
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
