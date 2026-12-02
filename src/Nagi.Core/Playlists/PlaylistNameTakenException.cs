namespace Nagi.Core.Playlists;

public sealed class PlaylistNameTakenException(string name)
    : InvalidOperationException($"A playlist named '{name}' already exists.");
