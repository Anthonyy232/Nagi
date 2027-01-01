using System.Globalization;
using Nagi.Core.Platform;

namespace Nagi.Core.Scrobbling;

internal readonly record struct ScrobblingCredential(string Identity, string Secret, DateTime SinceUtc)
{
    public override string ToString() => Identity;

    public bool Save(ICredentialLockerService locker, string resource) =>
        locker.SaveCredential(resource, FormattableString.Invariant($"{SinceUtc.Ticks}|{Identity}"), Secret);

    public static ScrobblingCredential? Read(ICredentialLockerService locker, string resource)
    {
        if (locker.RetrieveCredential(resource) is not { UserName: { } name, Password: { Length: > 0 } secret } ||
            name.Split('|', 2) is not [var timestamp, { Length: > 0 } identity] ||
            !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks > DateTime.MaxValue.Ticks)
            return null;

        return new ScrobblingCredential(identity, secret, new DateTime(ticks, DateTimeKind.Utc));
    }
}
