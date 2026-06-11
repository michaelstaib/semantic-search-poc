using HotChocolate.Execution;
using Microsoft.Extensions.Options;

namespace HotChocolate.SemanticSearch;

internal sealed class SemanticSearchWarmupTask(
    SemanticSchemaSearchProvider provider,
    IOptionsMonitor<SemanticSchemaSearchOptions> optionsMonitor,
    ILogger<SemanticSearchWarmupTask> logger
) : IRequestExecutorWarmupTask
{
    public bool ApplyOnlyOnStartup => false;

    public async Task WarmupAsync(IRequestExecutor executor, CancellationToken ct)
    {
        var options = optionsMonitor.CurrentValue;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(options.WarmupTimeout);

        try
        {
            await provider
                .EnsureIndexAsync(executor.Schema, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            switch (options.WarmupFailureMode)
            {
                case WarmupFailureMode.ThrowAndFailExecutor:
                    throw;
                case WarmupFailureMode.DegradeToBM25WithLoudWarning:
                    logger.LogError(
                        ex,
                        "Semantic search warmup failed. Provider unavailable until next warmup."
                    );
                    break;
            }
        }
    }
}
