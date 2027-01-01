using Nagi.Core.Model;
using Nagi.Core.Platform;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Core.Playback;

internal sealed class TransientTrackCache
{
    private readonly Dictionary<Guid, Song> _tracks = new();
    private readonly Dictionary<string, Guid> _idsByPath = new(PathCanonicalizer.Comparer);

    public Song this[Guid songId] => _tracks[songId];

    public bool IsEmpty => _tracks.Count == 0;

    public bool ContainsKey(Guid songId) => _tracks.ContainsKey(songId);

    public bool TryGetValue(Guid songId, [MaybeNullWhen(false)] out Song song) => _tracks.TryGetValue(songId, out song);

    public Song? GetValueOrDefault(Guid songId) => _tracks.GetValueOrDefault(songId);

    public bool TryGetByPath(string filePath, [MaybeNullWhen(false)] out Song song)
    {
        if (_idsByPath.TryGetValue(filePath, out var songId)) return _tracks.TryGetValue(songId, out song);
        song = null;
        return false;
    }

    public Song GetOrAdd(Song song)
    {
        if (TryGetByPath(song.FilePath, out var existing)) return existing;
        _tracks[song.Id] = song;
        _idsByPath[song.FilePath] = song.Id;
        return song;
    }

    public void RetainOnly(PlaybackQueue queue)
    {
        foreach (var (id, song) in _tracks)
        {
            if (queue.Contains(id)) continue;
            _idsByPath.Remove(song.FilePath);
            _tracks.Remove(id);
        }
    }

    public void Clear()
    {
        _tracks.Clear();
        _tracks.TrimExcess();
        _idsByPath.Clear();
        _idsByPath.TrimExcess();
    }
}
