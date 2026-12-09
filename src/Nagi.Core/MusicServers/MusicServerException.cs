namespace Nagi.Core.MusicServers;

public enum MusicServerError
{
    InvalidAddress,

    Unreachable,

    SecureConnectionFailed,

    UnsupportedServer,

    ServerTooOld,

    SignInFailed,

    SignInMethodUnsupported,

    NoMusicLibrary,

    AlreadyAdded,

    DifferentAccount,

    SignInNotSaved,

    NotFound,

    ServerError
}

public sealed class MusicServerException(MusicServerError error, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public MusicServerError Error { get; } = error;
}
