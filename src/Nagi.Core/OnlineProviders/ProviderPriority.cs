namespace Nagi.Core.OnlineProviders;

internal static class ProviderPriority
{
    public static async Task<bool> TakeInOrderAsync<T>(IEnumerable<Task<ServiceResult<T>>> answers, Func<T, bool> take,
        CancellationToken cancellationToken)
        where T : class
    {
        var allAnswered = true;
        foreach (var answer in answers)
        {
            var result = await answer.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            allAnswered &= result.IsConclusive;
            if (result.Data is not null && take(result.Data)) return true;
        }

        return allAnswered;
    }
}
