// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;

namespace SilexGis.Infrastructure.Analysis;

/// <summary>Runs a tool again when it stopped on a fault of the program's own timing.</summary>
/// <remarks>
/// Several WhiteboxTools 2.4.0 tools (FillDepressions, Sink and DepthInSink among them) hand their
/// raster to worker threads and take it back when the last answer arrives, without waiting for the
/// threads to have let go of it. When one has not, the program stops with
/// "Error unwrapping 'output'" and exit code 101. It says nothing about the input: the same run
/// succeeds the next time. On a busy machine it was measured in up to a quarter of the runs, so
/// eight tries leave about one run in a hundred thousand to fail.
/// </remarks>
public static class WhiteboxRetry
{
    public const int MaxAttempts = 8;

    /// <summary>What a program written in Rust exits with when one of its own checks fails.</summary>
    private const int PanicExitCode = 101;

    private const string ThreadFault = "Error unwrapping";

    /// <summary>
    /// Runs the tool, and again while it stops on that fault. Any other ending, good or bad, is
    /// answered as it is; the outputs of a stopped try are removed first, since a run may not
    /// overwrite a file.
    /// </summary>
    /// <remarks>
    /// All the tries together have the time one run is given: each gets what those before it left.
    /// </remarks>
    /// <exception cref="TimeoutException">The tries together took longer than the request allows.</exception>
    public static async Task<WhiteboxRunResult> RunSteadilyAsync(
        this IWhiteboxTools tools, WhiteboxRunRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        for (var attempt = 1; ; attempt++)
        {
            var left = request.Timeout - (attempt == 1 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(started));
            if (left <= TimeSpan.Zero && attempt > 1)
            {
                throw new TimeoutException("The analysis program kept stopping until its time was used up.");
            }

            var result = await tools.RunAsync(request with { Timeout = left }, ct);
            if (result.Succeeded || attempt >= MaxAttempts || !IsThreadFault(result))
            {
                return result;
            }

            foreach (var output in request.Arguments.Where(a => a.Kind == WhiteboxArgumentKind.Output))
            {
                File.Delete(Path.Combine(request.WorkDirectory, output.Value!));
            }
        }
    }

    private static bool IsThreadFault(WhiteboxRunResult result) =>
        result.ExitCode == PanicExitCode && result.OutputTail.Contains(ThreadFault, StringComparison.Ordinal);
}
