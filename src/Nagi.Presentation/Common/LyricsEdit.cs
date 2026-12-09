namespace Nagi.Presentation.Common;

public enum LyricsEditAction
{
    Save,
    Remove
}

public sealed record LyricsEdit(LyricsEditAction Action, string Lyrics = "");
