using System.Text;

namespace Nagi.Core.Library;

public static class LibrarySearch
{
    public static string Fold(string text)
    {
        if (Ascii.IsValid(text)) return text.ToLowerInvariant();

        var decomposed = text.Normalize(NormalizationForm.FormD);
        // Keep script-specific marks (e.g. kana voicing) and symbol overlays such as ≠.
        if (decomposed.AsSpan().ContainsAnyInRange('\u0300', '\u036F'))
        {
            var key = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed)
            {
                if (c is >= '\u0300' and <= '\u036F' && key.Length > 0 && char.IsLetter(key[^1])) continue;
                key.Append(c);
            }

            text = key.ToString();
        }

        // Uppercase unifies Greek sigma forms, lowercase unifies capital and small sharp S.
        return text.Normalize().ToUpperInvariant().ToLowerInvariant().Replace('ø', 'o');
    }
}
