using System.ComponentModel;

namespace Nagi.Presentation.Common;

/// <summary>
///     An item the user can switch on or off and reorder.
/// </summary>
public interface IToggleItem : INotifyPropertyChanged
{
    bool IsEnabled { get; set; }

    string DisplayName { get; }

    AppIcon Icon { get; }

    string? Description => null;

    // Keeps the saved order and visibility of the items this version knows, with current labels and icons. An item
    // the saved list lacks, such as one added since it was saved, goes in at its default position.
    static List<T> MergeWithDefaults<T>(List<T> saved, List<T> defaults, Func<T, string> key) where T : IToggleItem
    {
        var merged = saved.DistinctBy(key, StringComparer.OrdinalIgnoreCase)
            .Join(defaults, key, key, (configuration, definition) =>
            {
                definition.IsEnabled = configuration.IsEnabled;
                return definition;
            }, StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (var i = 0; i < defaults.Count; i++)
        {
            if (!merged.Contains(defaults[i])) merged.Insert(Math.Min(i, merged.Count), defaults[i]);
        }

        return merged;
    }
}
