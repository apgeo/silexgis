// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// Where a running step reports how far it has got. Only the latest report is kept, and it is
/// written at most once a second, fenced on the attempt of the step and of its job, so a step that reports on every line it
/// reads costs one row update a second and a late runner's progress is dropped.
/// </summary>
public sealed class StepProgressWriter(IServiceScopeFactory scopes, Guid stepRunId, long jobId, int attempt, ILogger logger)
    : IProgress<StepProgress>, IAsyncDisposable
{
    private const int MaxMessageLength = 300;

    private static readonly TimeSpan WriteEvery = TimeSpan.FromSeconds(1);

    private readonly CancellationTokenSource stopping = new();
    private StepProgress? latest;
    private StepProgress? written;
    private Task? loop;
    private int disposed;

    public void Start() => loop ??= Task.Run(LoopAsync);

    public void Report(StepProgress value) => Volatile.Write(ref latest, value);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        await stopping.CancelAsync();
        if (loop is not null)
        {
            await loop;
        }

        stopping.Dispose();
    }

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(WriteEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping.Token))
            {
                var now = Volatile.Read(ref latest);
                if (now is null || ReferenceEquals(now, written))
                {
                    continue;
                }

                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var fraction = now.Fraction is { } f ? Math.Clamp(f, 0, 1) : (double?)null;
                    var message = now.Message is { Length: > MaxMessageLength } text ? text[..MaxMessageLength] : now.Message;
                    // Only a stage of the closed list is stored as one; its words stay the message.
                    var code = now.Code is { } said && StepProgressCodes.All.Contains(said, StringComparer.Ordinal) ? said : null;
                    await PipelineRunsSql.ReportProgressAsync(
                        scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), stepRunId, jobId, attempt, fraction, message, code, stopping.Token);
                    written = now;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "Pipeline step {StepRunId}: its progress could not be written", stepRunId);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
