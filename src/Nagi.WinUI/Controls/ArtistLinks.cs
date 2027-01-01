using Nagi.Core.Model;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Nagi.Presentation.Lists;
using ArtistNames = Nagi.Presentation.Lists.ArtistLinks;
using Nagi.WinUI.Styles;

namespace Nagi.WinUI.Controls;

public sealed partial class ArtistLinks : UserControl
{
    public static readonly DependencyProperty CreditsProperty = DependencyProperty.Register(
        nameof(Credits), typeof(IReadOnlyList<ArtistLink>), typeof(ArtistLinks), new PropertyMetadata(null, OnLinksChanged));

    public static readonly DependencyProperty SongProperty = DependencyProperty.Register(
        nameof(Song), typeof(Song), typeof(ArtistLinks), new PropertyMetadata(null, OnLinksChanged));

    public static readonly DependencyProperty AlbumArtistsProperty = DependencyProperty.Register(
        nameof(AlbumArtists), typeof(ICollection<AlbumArtist>), typeof(ArtistLinks), new PropertyMetadata(null, OnLinksChanged));

    public static readonly DependencyProperty ArtistNameProperty = DependencyProperty.Register(
        nameof(ArtistName), typeof(string), typeof(ArtistLinks), new PropertyMetadata(null, OnLinksChanged));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(ArtistLinks), new PropertyMetadata(null, OnCommandChanged));

    private readonly Grid _links = new();

    public ArtistLinks()
    {
        IsTabStop = false;
        Content = _links;
        UpdateLinks();
    }

    public IReadOnlyList<ArtistLink>? Credits
    {
        get => (IReadOnlyList<ArtistLink>?)GetValue(CreditsProperty);
        set => SetValue(CreditsProperty, value);
    }

    public Song? Song
    {
        get => (Song?)GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    public ICollection<AlbumArtist>? AlbumArtists
    {
        get => (ICollection<AlbumArtist>?)GetValue(AlbumArtistsProperty);
        set => SetValue(AlbumArtistsProperty, value);
    }

    public string? ArtistName
    {
        get => (string?)GetValue(ArtistNameProperty);
        set => SetValue(ArtistNameProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    private static void OnLinksChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((ArtistLinks)d).UpdateLinks();

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        foreach (var child in ((ArtistLinks)d)._links.Children)
            if (child is HyperlinkButton link) link.Command = (ICommand?)e.NewValue;
    }

    private void UpdateLinks()
    {
        var links = Credits ?? ArtistNames.GetLinks(Song, AlbumArtists, ArtistName ?? Song?.ArtistName);
        if (_links.Children.Count == 2 * links.Count - 1 && _links.Children[0] is HyperlinkButton)
        {
            for (var i = 0; i < links.Count; i++)
            {
                var button = (HyperlinkButton)_links.Children[2 * i];
                ((TextBlock)button.Content).Text = links[i].Name;
                button.CommandParameter = links[i].Target;
            }
            return;
        }

        _links.Children.Clear();
        _links.ColumnDefinitions.Clear();
        if (links.Count == 0)
        {
            AddCell(CreateTrimmedText(Artist.UnknownArtistName), isLast: true);
            return;
        }

        for (var i = 0; i < links.Count; i++)
        {
            var isLast = i == links.Count - 1;
            var link = new HyperlinkButton
            {
                Style = (Style)Application.Current.Resources[AppResourceKeys.SongListHyperlinkButtonStyle],
                Content = CreateTrimmedText(links[i].Name),
                Command = Command,
                CommandParameter = links[i].Target
            };
            link.SetBinding(FontSizeProperty, new Binding { Source = this, Path = new PropertyPath(nameof(FontSize)) });
            link.SetBinding(ForegroundProperty, new Binding { Source = this, Path = new PropertyPath(nameof(Foreground)) });
            AddCell(link, isLast);

            if (!isLast)
                AddCell(new TextBlock
                {
                    Text = Artist.ArtistSeparator.Trim(),
                    Margin = new Thickness(4, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                }, isLast: false);
        }
    }

    private static TextBlock CreateTrimmedText(string text) => new()
    {
        Text = text,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void AddCell(FrameworkElement element, bool isLast)
    {
        _links.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = isLast ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
        });
        Grid.SetColumn(element, _links.ColumnDefinitions.Count - 1);
        _links.Children.Add(element);
    }
}
