namespace Nagi.Core.Library;

public static class Paging
{
    // Also the page size of a list shown whole: every page re-counts and re-sorts the whole list.
    public const int MaxPageSize = 5000;

    internal static void Sanitize(ref int pageNumber, ref int pageSize)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
    }
}
