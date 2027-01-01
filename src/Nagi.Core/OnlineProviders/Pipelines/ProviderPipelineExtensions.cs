using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;

namespace Nagi.Core.OnlineProviders.Pipelines;

internal sealed class ProviderRequestSkippedException : OperationCanceledException;

internal static class ProviderPipelineExtensions
{
    public static async ValueTask<T> ExecuteWithFallbackAsync<T>(
        this ProviderPipelineProvider pipelines,
        string providerId,
        Func<CancellationToken, ValueTask<HttpResponseMessage>> httpCall,
        Func<HttpResponseMessage, CancellationToken, ValueTask<T>> processResponse,
        T fallback,
        ILogger logger,
        string operationDescription,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await pipelines
                .ExecuteAsync(providerId, httpCall, cancellationToken).ConfigureAwait(false);
            return await processResponse(response, cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderRequestSkippedException)
        {
            return fallback;
        }
        catch (BrokenCircuitException)
        {
            logger.LogDebug("{ProviderId} circuit is open; skipping {Operation}.",
                providerId, operationDescription);
            return fallback;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient reports its own timeout as TaskCanceledException/OperationCanceledException.
            logger.LogWarning(ex, "{ProviderId} timed out during {Operation}.",
                providerId, operationDescription);
            return fallback;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "{ProviderId} transport failure during {Operation}.",
                providerId, operationDescription);
            return fallback;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "{ProviderId} unexpected error during {Operation}.",
                providerId, operationDescription);
            return fallback;
        }
    }
}
