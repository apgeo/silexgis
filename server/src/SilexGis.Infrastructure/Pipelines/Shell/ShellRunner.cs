// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Shell;

/// <summary>How a job's commands ended. There is one only once nothing of the job can still be running.</summary>
/// <param name="ExitCode">The commands' exit code, as the launcher that ran them wrote it.</param>
/// <param name="KilledBy">Which limit ended them, or null.</param>
/// <param name="Reported">Whether the launcher left a report: without one the runner's life ended before the commands did.</param>
/// <param name="TooMuch">Whether the runner ended them because they had written more than they may.</param>
public sealed record ShellOutcome(int ExitCode, string? KilledBy, bool Reported = true, bool TooMuch = false);

/// <summary>How long a <see cref="ShellRunner"/> waits; a test shortens it.</summary>
/// <param name="Away">
/// How long a runner that shows no life is waited for. Docker waits up to a minute before it starts a
/// container anew that keeps ending early.
/// </param>
/// <param name="Stop">
/// How long commands that were asked to stop are waited for, while the runner lives: the launcher's
/// own time for it, the runner's behind that, and the runner's start.
/// </param>
/// <param name="Quiet">How long the runner's beat may stay the same before it counts as showing no life.</param>
/// <param name="Tick">The time between two looks.</param>
public sealed record ShellWaits(TimeSpan Away, TimeSpan Stop, TimeSpan Quiet, TimeSpan Tick)
{
    public static readonly ShellWaits Default = new(
        TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250));
}

/// <summary>
/// One step's turn at an image's command runner: a container of the operator's with no network,
/// reached only through a folder it shares with the application.
/// </summary>
/// <remarks>
/// <para>
/// The application writes a job into the folder and reads what the runner leaves there; nothing is
/// sent to it and no secret is in the folder. The runner says in <c>ready.json</c> which image it
/// was built from and how well the kernel can confine a command. A runner built from another image
/// than the operator configured is not used.
/// </para>
/// <para>
/// A job is over when a later life of the runner says so (<c>over</c> in the job's folder). The runner
/// is the first process of its container and ends after every job, with it everything the job
/// started, and Docker starts it anew: so the word rests on the kernel, and on nothing the job's
/// commands could have reached — not on the launcher's report, which is read only then and believed
/// only for the exit code and the limit. Until that word nothing of the job is read, moved or
/// removed, however long ago it was handed over.
/// </para>
/// <para>
/// The runner has an account of its own, in the application's group. The kernel counts some things per
/// account for the whole machine (what epoll watches, the pages of pipes, waiting signals), and
/// commands that used them up would take them from every process of their account. So what is made
/// here is opened to the group, and the runner's next life opens what the commands made, before it
/// says that the job is over. While they run the runner sums what they write, since only it can look
/// into every folder of theirs.
/// </para>
/// <para>
/// No date is asked anywhere: a command can set the date of any file and folder of the account it
/// shares with the application, whatever confines it. The runner lives when its beat is seen to
/// change, by the clock here; and whether a folder is abandoned follows from who holds the turn and
/// from the words in the folder (<see cref="MayRemove"/>).
/// </para>
/// <para>
/// One step at a time holds the turn, from before its job's folder is made until that is gone, so no
/// job lies in the folder beside another's running commands. The turn is a lock on an open file: the
/// kernel gives it back when the application ends, however it ends.
/// </para>
/// </remarks>
public sealed class ShellRunner : IDisposable
{
    public const string ReadySchema = "silexgis/shell-runner@2";

    /// <summary>
    /// The oldest Landlock used: from this one on (Linux 6.12) a command can signal nothing outside its
    /// own confinement, so it cannot take its launcher, and with it the launcher's limits, out of the way.
    /// </summary>
    public const int LeastLandlock = 6;

    /// <summary>The most the commands may have written at any moment, in bytes.</summary>
    public const long MaxBytes = 512L * 1024 * 1024;

    /// <summary>
    /// The most files and folders the commands may have at any moment, an unpacked archive beside
    /// their output included: an empty file takes no bytes and still one of the disk's entries.
    /// </summary>
    public const int MaxEntries = 50_000;

    /// <summary>The most that is read of what the commands print: a little over what the runner keeps, so that its word that it cut it is read too.</summary>
    private const long MaxPrinted = 17L * 1024 * 1024;

    private const int SmallFile = 16 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ShellImageOptions image;
    private readonly TimeProvider clock;
    private readonly ShellWaits waits;
    private readonly FileStream turn;
    private string? beat;
    private long? beaten;

    private ShellRunner(ShellImageOptions image, TimeProvider clock, ShellWaits waits, FileStream turn)
    {
        this.image = image;
        this.clock = clock;
        this.waits = waits;
        this.turn = turn;
    }

    private string Jobs => Path.Combine(image.WorkDir, "jobs");

    private string Gone => Path.Combine(image.WorkDir, "gone");

    /// <summary>
    /// Waits for the turn at the runner of <paramref name="image"/>, then for the runner to show that it
    /// lives and can be used, and clears away what earlier jobs left. Disposing gives the turn back.
    /// </summary>
    /// <exception cref="StepTransientException">
    /// The runner is not there or cannot be used, or an earlier job may still be running in it. The
    /// message says which, for whoever runs this server.
    /// </exception>
    public static async Task<ShellRunner> OpenAsync(ShellImageOptions image, TimeProvider clock, CancellationToken ct, ShellWaits? waits = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(clock);
        waits ??= ShellWaits.Default;
        var runner = new ShellRunner(image, clock, waits, await TurnAsync(Path.Combine(image.WorkDir, "turn.lock"), waits.Tick, ct));
        try
        {
            await runner.FindAsync(ct);
            await runner.ClearAsync(ct);
            return runner;
        }
        catch
        {
            runner.Dispose();
            throw;
        }
    }

    public void Dispose() => turn.Dispose();

    /// <summary>Makes a job's folder, with everything but the word that it is whole.</summary>
    public string MakeJob()
    {
        var job = Path.Combine(Jobs, Guid.NewGuid().ToString("N"));
        foreach (var folder in (string[])["in", "run/out", "run/tmp"])
        {
            Directory.CreateDirectory(Path.Combine([job, .. folder.Split('/')]));
        }

        if (!OperatingSystem.IsWindows())
        {
            // The runner writes beside the job's own words, and its commands under run/; what they are
            // given in in/ they only read.
            const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
            foreach (var folder in (string[])[job, Path.Combine(job, "run"), Path.Combine(job, "run", "out"), Path.Combine(job, "run", "tmp")])
            {
                File.SetUnixFileMode(folder, shared);
            }
        }

        return job;
    }

    /// <summary>
    /// Hands <paramref name="job"/> to the runner and waits until it is over, passing what the commands
    /// print to <paramref name="print"/>. Stopping is asked of the runner and waited for.
    /// </summary>
    /// <param name="stop">Cancelled to stop the commands.</param>
    /// <param name="print">Takes what they print, in pieces.</param>
    /// <returns>How they ended; null when nobody said that they have, and they may still be running.</returns>
    public async Task<ShellOutcome?> RunAsync(string job, string script, int? seconds, Action<string> print, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(print);
        await File.WriteAllTextAsync(Path.Combine(job, "script"), script, Utf8, CancellationToken.None);
        if (seconds is { } most)
        {
            await File.WriteAllTextAsync(Path.Combine(job, "seconds"), most.ToString(CultureInfo.InvariantCulture), Utf8, CancellationToken.None);
        }

        await File.WriteAllTextAsync(Path.Combine(job, "bytes"), MaxBytes.ToString(CultureInfo.InvariantCulture), Utf8, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(job, "entries"), MaxEntries.ToString(CultureInfo.InvariantCulture), Utf8, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(job, "go"), string.Empty, CancellationToken.None);

        var decoder = Encoding.UTF8.GetDecoder();
        long printed = 0;
        long? asked = null;
        while (true)
        {
            // Looked at before the log is read: once it is there, the log grows no more.
            var over = IsOver(job);
            printed = await PrintAsync(Path.Combine(job, "log"), printed, decoder, print);
            if (over)
            {
                return Read(await UntrustedFiles.ReadHeadAsync(image.WorkDir, Path.Combine(job, "report"), SmallFile, CancellationToken.None))
                    with { TooMuch = File.Exists(Path.Combine(job, "too-much")) };
            }

            if (stop.IsCancellationRequested && asked is null)
            {
                if (Withdraw(job))
                {
                    return new ShellOutcome(0, StepResourceSummary.KilledByCancel);
                }

                await AskToStopAsync(job);
                asked = clock.GetTimestamp();
            }

            if (!await LivesAsync(waits.Away) || (asked is { } since && clock.GetElapsedTime(since) > waits.Stop))
            {
                return null;
            }

            await Task.Delay(waits.Tick, clock, CancellationToken.None);
        }
    }

    /// <summary>Removes a job's folder, unless something of the job may still be running: then the next turn that can does.</summary>
    public void End(string job)
    {
        if (MayRemove(job))
        {
            Remove(job);
        }
    }

    /// <summary>
    /// Whether nothing can be running in a job's folder: it is over, or it was taken back before the
    /// runner took it, or it was never handed over whole. Asked only by whoever holds the turn, so no
    /// other step is about to hand it over.
    /// </summary>
    /// <remarks>
    /// A job is taken by renaming its <c>go</c> to <c>taken</c> and taken back by renaming the same
    /// file, so exactly one of the two happens; and a command cannot write or remove either.
    /// </remarks>
    private static bool MayRemove(string job) =>
        IsOver(job) || Withdraw(job) || (!File.Exists(Path.Combine(job, "go")) && !File.Exists(Path.Combine(job, "taken")));

    private static bool IsOver(string job) => File.Exists(Path.Combine(job, "over"));

    private static bool Withdraw(string job)
    {
        try
        {
            File.Move(Path.Combine(job, "go"), Path.Combine(job, "back"), overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Task AskToStopAsync(string job) => File.WriteAllTextAsync(Path.Combine(job, "stop"), string.Empty, CancellationToken.None);

    /// <summary>
    /// Out of the runner's sight in one step first, so that no folder is ever met there with only
    /// some of its words left; what cannot be removed from there now is tried again at the next turn.
    /// </summary>
    private void Remove(string job)
    {
        Directory.CreateDirectory(Gone);
        var gone = Path.Combine(Gone, Path.GetFileName(job));
        try
        {
            Directory.Move(job, gone);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        UntrustedFiles.DeleteTree(gone);
    }

    private static async Task<FileStream> TurnAsync(string path, TimeSpan tick, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another step's turn.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw Unavailable("The folder shared with the command runner is not there, or this application cannot write to it.", e);
            }

            await Task.Delay(tick, ct);
        }
    }

    private async Task FindAsync(CancellationToken ct)
    {
        var since = clock.GetTimestamp();
        while (await WhyNotAsync(ct) is { } reason)
        {
            if (clock.GetElapsedTime(since) > waits.Away)
            {
                throw Unavailable(reason);
            }

            await Task.Delay(waits.Tick, clock, ct);
        }
    }

    /// <summary>Why the runner cannot be used as it is now, or null when it can.</summary>
    private async Task<string?> WhyNotAsync(CancellationToken ct)
    {
        if (!await LivesAsync(waits.Quiet))
        {
            return "The command runner is not there: its container shows no life.";
        }

        if (UntrustedFiles.IsLink(Jobs) || !Directory.Exists(Jobs))
        {
            return "The command runner's folder is not as it makes it.";
        }

        var ready = await UntrustedFiles.ReadHeadAsync(image.WorkDir, Path.Combine(image.WorkDir, "ready.json"), SmallFile, ct);
        try
        {
            using var document = JsonDocument.Parse(ready ?? "null");
            var root = document.RootElement;
            return root.ValueKind != JsonValueKind.Object || Text(root, "schema") != ReadySchema
                    ? "The command runner is of another version than this application: build it again."
                : Text(root, "image") != image.Image
                    ? "The command runner was built from another image than the one configured: build it again."
                : Whole(root, "landlockAbi") is not >= LeastLandlock
                    ? "This server's kernel is too old to confine a repository's commands: they need Linux 6.12 or later, with Landlock switched on."
                : null;
        }
        catch (JsonException)
        {
            return "The command runner does not say what it is.";
        }
    }

    /// <summary>
    /// Whether the runner's beat has been seen to change within <paramref name="within"/>. The first
    /// look tells nothing: the file is there after the runner has gone.
    /// </summary>
    private async Task<bool> LivesAsync(TimeSpan within)
    {
        var now = await UntrustedFiles.ReadHeadAsync(image.WorkDir, Path.Combine(image.WorkDir, "beat"), 64, CancellationToken.None);
        if (now is not null && now != beat)
        {
            beaten = beat is null ? beaten : clock.GetTimestamp();
            beat = now;
        }

        return beaten is { } at && clock.GetElapsedTime(at) <= within;
    }

    /// <summary>
    /// Clears away what earlier turns left. With the turn held, every folder is one whose step has
    /// ended, or whose application did. One whose commands may still run is asked to stop, since
    /// nobody waits for it, and is waited for: this step's files are not to lie beside them.
    /// </summary>
    private async Task ClearAsync(CancellationToken ct)
    {
        if (Directory.Exists(Gone))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(Gone))
            {
                UntrustedFiles.DeleteTree(entry);
            }
        }

        foreach (var entry in Directory.GetFileSystemEntries(Jobs))
        {
            if (UntrustedFiles.IsLink(entry) || !Directory.Exists(entry))
            {
                UntrustedFiles.DeleteTree(entry);
                continue;
            }

            if (!MayRemove(entry))
            {
                await AskToStopAsync(entry);
                for (var since = clock.GetTimestamp(); !MayRemove(entry); await Task.Delay(waits.Tick, clock, ct))
                {
                    if (clock.GetElapsedTime(since) > waits.Stop)
                    {
                        throw Unavailable("Commands of an earlier build may still be running in the command runner; nothing of theirs was removed, and nothing new is started beside them.");
                    }
                }
            }

            Remove(entry);
        }
    }

    private async Task<long> PrintAsync(string log, long from, Decoder decoder, Action<string> print)
    {
        if (!UntrustedFiles.EntryExists(log) || UntrustedFiles.LinkOnTheWay(image.WorkDir, log))
        {
            return from;
        }

        await using var stream = UntrustedFiles.OpenRegularFile(log);
        // No further than it goes now: commands that never stop printing are not to keep this here.
        if (stream is null || Math.Min(stream.Length, MaxPrinted) is var end && end <= from)
        {
            return from;
        }

        stream.Position = from;
        var bytes = new byte[64 * 1024];
        var characters = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        while (from < end
            && await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, end - from)), CancellationToken.None) is var read and > 0)
        {
            var count = decoder.GetChars(bytes, 0, read, characters, 0, flush: false);
            if (count > 0)
            {
                print(new string(characters, 0, count));
            }

            from += read;
        }

        return from;
    }

    /// <summary>What the launcher wrote. Anything but its plain word that the commands ended with no error is read as one.</summary>
    private static ShellOutcome Read(string? report)
    {
        if (report is null)
        {
            return new ShellOutcome(1, null, Reported: false);
        }

        try
        {
            using var document = JsonDocument.Parse(report);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var clean = root.TryGetProperty("started", out var started) && started.ValueKind == JsonValueKind.True
                    && Whole(root, "leftoversRemaining") == 0;
                var code = Whole(root, "exitCode") ?? 1;
                return new ShellOutcome(clean ? code : Math.Max(code, 1), Text(root, "killedBy"));
            }
        }
        catch (JsonException)
        {
            // Answered below: nothing is known of how it ended.
        }

        return new ShellOutcome(1, null);
    }

    private static StepTransientException Unavailable(string message, Exception? inner = null) =>
        new(PipelineFailureSentences.ShellUnavailable, message, inner);

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Whole(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var whole) ? whole : null;
}
