namespace Nagi.Core.Library;

public static class Paging
{
    public const int MaxPageSize = 5000;

    internal static int SanitizeAndGetOffset(ref int pageNumber, ref int pageSize)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        return (int)Math.Min((long)(pageNumber - 1) * pageSize, int.MaxValue);
    }
}
