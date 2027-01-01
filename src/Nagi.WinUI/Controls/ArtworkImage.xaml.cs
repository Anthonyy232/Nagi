using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nagi.WinUI.Helpers;

namespace Nagi.WinUI.Controls;

public sealed partial class ArtworkImage : UserControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(ArtworkImage), new PropertyMetadata(null));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(ArtworkImage), new PropertyMetadata(0d));

    public static readonly DependencyProperty IsCircularProperty = DependencyProperty.Register(
        nameof(IsCircular), typeof(bool), typeof(ArtworkImage), new PropertyMetadata(false));

    public static readonly DependencyProperty PlaceholderGlyphProperty = DependencyProperty.Register(
        nameof(PlaceholderGlyph), typeof(string), typeof(ArtworkImage), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty PlaceholderGlyphSizeProperty = DependencyProperty.Register(
        nameof(PlaceholderGlyphSize), typeof(double), typeof(ArtworkImage), new PropertyMetadata(48d));

    public ArtworkImage()
    {
        InitializeComponent();
    }

    public string? Source
    {
        get => (string?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public bool IsCircular
    {
        get => (bool)GetValue(IsCircularProperty);
        set => SetValue(IsCircularProperty, value);
    }

    public string PlaceholderGlyph
    {
        get => (string)GetValue(PlaceholderGlyphProperty);
        set => SetValue(PlaceholderGlyphProperty, value);
    }

    public double PlaceholderGlyphSize
    {
        get => (double)GetValue(PlaceholderGlyphSizeProperty);
        set => SetValue(PlaceholderGlyphSizeProperty, value);
    }

    private ImageSource? Decode(string? source, double size) =>
        BitmapImageFactory.CreateDecoded(source, (int)Math.Round(size));

    private CornerRadius ClipRadius(double size, bool isCircular) =>
        isCircular ? new CornerRadius(size / 2) : CornerRadius;

    private Visibility PlaceholderVisibility(string? source) =>
        string.IsNullOrEmpty(source) ? Visibility.Visible : Visibility.Collapsed;
}
