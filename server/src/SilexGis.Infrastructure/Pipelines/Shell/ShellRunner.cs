// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Shell;

/// <summary>How a command ended, as the launcher that ran it wrote.</summary>
/// <param name="ExitCode">The command's exit code.</param>
/// <param name="KilledBy">Which limit ended it, or null.</param>
/// <param name="Settled">Nothing it started can still be running: only then may what it left be read or removed.</param>
public sealed record ShellOutcome(int ExitCode, string? KilledBy, bool Settled);

/// <summary>
/// One image's command runner: a container of the operator's with no network, reached only through a
/// folder it shares with the application.
/// </summary>
/// <remarks>
/// <para>
/// The application writes a job into the folder and reads what the runner leaves there; nothing is
/// sent to it and no secret is in the folder. The runner says in <c>ready.json</c> which image it
/// was built from and that the kernel can confine a command, and touches that file while it lives.
/// A runner built from another image than the operator configured is not used.
/// </para>
/// <para>
/// A command writes only its own job's <c>run/</c>, and reads its job's <c>in/</c> and the image's
/// own folders. What it leaves is untrusted all the same, and is read through
/// <see cref="ShellOutputs"/>, once the launcher has said that nothing of it runs.
/// </para>
/// </remarks>
public sealed class ShellRunner(ShellImageOptions image, TimeProvider clock)
{
    public const string ReadySchema = "silexgis/shell-runner@1";

    /// <summary>The oldest Landlock that holds a file to its size and its place: truncation is confined from the third on.</summary>
    public const int LeastLandlock = 3;

    /// <summary>A runner that has not touched its file for this long is not there.</summary>
    public static readonly TimeSpan Alive = TimeSpan.FromSeconds(30);

    /// <summary>How long a job's folder stays when nobody could remove it at the job's end.</summary>
    public static readonly TimeSpan KeepAbandoned = TimeSpan.FromDays(1);

    private const int SmallFile = 16 * 1024;

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// The runner's word for this start, when it is there, is of the configured image and can confine
    /// a command; null otherwise.
    /// </summary>
    public async Task<string?> StartedAsync(CancellationToken ct)
    {
        var path = Path.Combine(image.WorkDir, "ready.json");
        if (await UntrustedFiles.ReadHeadAsync(image.WorkDir, path, SmallFile, ct) is not { } text
            || clock.GetUtcNow() - File.GetLastWriteTimeUtc(path) > Alive)
        {
            return null;
        }

        try
        {
            using var ready = JsonDocument.Parse(text);
            var root = ready.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && Text(root, "schema") == ReadySchema
                && Text(root, "image") == image.Image
                && Whole(root, "landlockAbi") >= LeastLandlock
                ? Text(root, "start")
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Makes a job's folder, with everything but the word that it is whole. Null when the shared
    /// folder is not as this application and the runner make it.
    /// </summary>
    public string? MakeJob()
    {
        var jobs = Path.Combine(image.WorkDir, "jobs");
        if (UntrustedFiles.IsLink(jobs) || !Directory.Exists(jobs))
        {
            return null;
        }

        RemoveAbandoned(jobs);
        var job = Path.Combine(jobs, Guid.NewGuid().ToString("N"));
        foreach (var folder in (string[])["in", "run/out", "run/tmp"])
        {
            Directory.CreateDirectory(Path.Combine([job, .. folder.Split('/')]));
        }

        return job;
    }

    /// <summary>
    /// Hands <paramref name="job"/> to the runner and waits for its end, passing what the commands
    /// print to <paramref name="print"/>. Stopping is asked of the runner and waited for, so that the
    /// answer is about commands that have ended.
    /// </summary>
    /// <param name="started">The runner's word when it was looked at last.</param>
    /// <param name="stop">Cancelled to stop the commands.</param>
    /// <param name="print">Takes what they print, in pieces.</param>
    /// <returns>How they ended; null when the runner went away with them.</returns>
    public async Task<ShellOutcome?> RunAsync(string job, string started, string script, int? seconds, Action<string> print, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(print);
        await File.WriteAllTextAsync(Path.Combine(job, "script"), script, Utf8, CancellationToken.None);
        if (seconds is { } most)
        {
            await File.WriteAllTextAsync(Path.Combine(job, "seconds"), most.ToString(System.Globalization.CultureInfo.InvariantCulture), Utf8, CancellationToken.None);
        }

        await File.WriteAllTextAsync(Path.Combine(job, "go"), string.Empty, CancellationToken.None);

        var decoder = Encoding.UTF8.GetDecoder();
        long printed = 0;
        var asked = false;
        var gone = 0;
        while (true)
        {
            // The report first and the log after it: once there is a report the log grows no more.
            var report = await UntrustedFiles.ReadHeadAsync(image.WorkDir, Path.Combine(job, "report"), SmallFile, CancellationToken.None);
            printed = await PrintAsync(Path.Combine(job, "log"), printed, decoder, print);
            if (report is not null)
            {
                return Read(report);
            }

            // Taken back a moment ago and still not begun: the runner takes a job right after it finds
            // the word that it is whole, so by now it never will.
            if (asked && !File.Exists(Path.Combine(job, "taken")))
            {
                return new ShellOutcome(0, StepResourceSummary.KilledByCancel, Settled: true);
            }

            if (stop.IsCancellationRequested && !asked)
            {
                await File.WriteAllTextAsync(Path.Combine(job, "stop"), string.Empty, CancellationToken.None);
                asked = true;
                File.Delete(Path.Combine(job, "go"));
            }

            // A runner that started anew has forgotten the job it had; one it had not taken is still
            // waiting for it. Looked at twice, because a runner that is starting touches nothing yet.
            var now = await StartedAsync(CancellationToken.None);
            var taken = File.Exists(Path.Combine(job, "taken"));
            if (now is null || (taken && now != started))
            {
                if (++gone * Tick >= Alive)
                {
                    return null;
                }
            }
            else
            {
                gone = 0;
            }

            await Task.Delay(Tick, CancellationToken.None);
        }
    }

    private async Task<long> PrintAsync(string log, long from, Decoder decoder, Action<string> print)
    {
        if (!UntrustedFiles.EntryExists(log) || UntrustedFiles.LinkOnTheWay(image.WorkDir, log))
        {
            return from;
        }

        await using var stream = UntrustedFiles.OpenRegularFile(log);
        if (stream is null || stream.Length <= from)
        {
            return from;
        }

        stream.Position = from;
        var bytes = new byte[64 * 1024];
        var characters = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var read = await stream.ReadAsync(bytes, CancellationToken.None);
        while (read > 0)
        {
            var count = decoder.GetChars(bytes, 0, read, characters, 0, flush: false);
            if (count > 0)
            {
                print(new string(characters, 0, count));
            }

            from += read;
            read = await stream.ReadAsync(bytes, CancellationToken.None);
        }

        return from;
    }

    private static ShellOutcome Read(string report)
    {
        try
        {
            using var document = JsonDocument.Parse(report);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("started", out var started))
            {
                return new ShellOutcome(
                    started.ValueKind == JsonValueKind.True && Text(root, "killedBy") is null && Whole(root, "exitCode") is { } code
                        ? code
                        : Math.Max(Whole(root, "exitCode") ?? 1, 1),
                    Text(root, "killedBy"),
                    started.ValueKind == JsonValueKind.False || (started.ValueKind == JsonValueKind.True && Whole(root, "leftoversRemaining") == 0));
            }
        }
        catch (JsonException)
        {
            // Answered below: nothing is known of how it ended.
        }

        return new ShellOutcome(1, null, Settled: false);
    }

    /// <summary>Folders of jobs whose application or runner went away under them. No job is this old: a step's own time is hours.</summary>
    private void RemoveAbandoned(string jobs)
    {
        foreach (var folder in Directory.EnumerateFileSystemEntries(jobs))
        {
            if (clock.GetUtcNow() - Directory.GetLastWriteTimeUtc(folder) > KeepAbandoned)
            {
                UntrustedFiles.DeleteTree(folder);
            }
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Whole(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var whole) ? whole : null;
}
