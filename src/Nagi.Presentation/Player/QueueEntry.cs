using CommunityToolkit.Mvvm.ComponentModel;
using Nagi.Core.Model;
using Nagi.Presentation.Lists;

namespace Nagi.Presentation.Player;

public sealed partial class QueueEntry(Song song, int position) : ObservableObject
{
    public Guid Id { get; } = song.Id;
    [ObservableProperty] public partial int Position { get; set; } = position;
    public string Title { get; } = song.Title;
    public string ArtistName { get; } = song.ArtistName;
    public IReadOnlyList<ArtistLink> Credits { get; } = ArtistLinks.GetLinks(song, null, song.ArtistName);
    public string GenreText { get; } = song.Genres.Count switch
    {
        0 => string.Empty,
        1 => song.Genres.First().Name,
        _ => string.Join(", ", song.Genres.Select(g => g.Name).Order())
    };
    public TimeSpan Duration { get; } = song.Duration;
    public override string ToString() => $"{Title} — {ArtistName}";
}
