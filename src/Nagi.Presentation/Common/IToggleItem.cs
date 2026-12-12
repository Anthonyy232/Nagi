using System.ComponentModel;

namespace Nagi.Presentation.Common;

public interface IToggleItem : INotifyPropertyChanged
{
    bool IsEnabled { get; set; }

    string DisplayName { get; }

    AppIcon Icon { get; }

    string? Description => null;

    static List<T> MergeWithDefaults<T>(List<T> saved, List<T> defaults, Func<T, string> key) where T : IToggleItem
    {
        var merged = saved.Where(item => item is not null)
            .DistinctBy(key, StringComparer.OrdinalIgnoreCase)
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
