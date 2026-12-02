namespace Nagi.Core.Library;

public static class Paging
{
    /// <summary>
    ///     The largest page a paged query returns. A list that shows every item at once loads pages of this size;
    ///     every page re-counts and re-sorts the whole list, so fewer, larger pages load it far faster.
    /// </summary>
    public const int MaxPageSize = 5000;

    internal static void Sanitize(ref int pageNumber, ref int pageSize)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
    }
}
