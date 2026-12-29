// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Files;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stands in for the command runner's container: takes the jobs the application leaves in the shared
/// folder and answers them as the test says, through the same files and in the same order as the
/// real one, whose next life says that a job is over. It runs no command.
/// </summary>
public sealed class FakeShellRunner : IAsyncDisposable
{
    public static readonly string Image = $"docker.io/invented/tools@sha256:{new string('a', 64)}";

    private CancellationTokenSource ended = new();
    private Task? serving;
    private long beats;

    public FakeShellRunner(string root)
    {
        WorkDir = Path.Combine(root, "shell-work");
        Directory.CreateDirectory(Path.Combine(WorkDir, "jobs"));
    }

    public string WorkDir { get; }

    public string Jobs => Path.Combine(WorkDir, "jobs");

    /// <summary>What the commands do, given the job's folder: writes under <c>run/out</c>, answers what they print.</summary>
    public Func<string, string> Does { get; set; } = _ => string.Empty;

    /// <summary>The launcher's report, or null to end without one.</summary>
    public string? Report { get; set; } = Ended(0);

    /// <summary>Whether the runner is started anew after a job, and so says that it is over; not, it goes away with the job.</summary>
    public bool ComesBack { get; set; } = true;

    /// <summary>Whether the runner notices the stop file: then, and only then, a job in <see cref="Endless"/> ends.</summary>
    public bool Endless { get; set; }

    /// <summary>Whether it ends the commands because they wrote too much, and says so.</summary>
    public bool TooMuch { get; set; }

    /// <summary>The scripts it was handed, in order.</summary>
    public List<string> Scripts { get; } = [];

    /// <summary>The names of the files each job was given.</summary>
    public List<IReadOnlyList<string>> Given { get; } = [];

    /// <summary>How many folders lay beside each job when it was taken.</summary>
    public List<int> Beside { get; } = [];

    public static string Ended(int exitCode, string? killedBy = null, int left = 0) =>
        $$"""{"started":true,"killedBy":{{(killedBy is null ? "null" : $"\"{killedBy}\"")}},"leftoversRemaining":{{left}},"exitCode":{{exitCode}}}""";

    public IReadOnlyDictionary<string, string?> Settings(string name = "tools") => new Dictionary<string, string?>
    {
        ["Pipeline:ShellImages:0:Name"] = name,
        ["Pipeline:ShellImages:0:Image"] = Image,
        ["Pipeline:ShellImages:0:WorkDir"] = WorkDir,
    };

    /// <summary>What the runner says of itself.</summary>
    public void Ready(string? image = null, int landlock = 6, string schema = "silexgis/shell-runner@2") => File.WriteAllText(
        Path.Combine(WorkDir, "ready.json"),
        $$"""{"schema":"{{schema}}","image":"{{image ?? Image}}","landlockAbi":{{landlock}}}""");

    /// <summary>Starts it: from now on it shows that it lives, and serves unless <paramref name="serves"/> says not.</summary>
    public void Start(bool serves = true, bool ready = true)
    {
        if (ready)
        {
            Ready();
        }

        // As the real one's start: whatever was taken belonged to a life that is over. Done before this
        // returns, so that a job a test puts there afterwards is one of this life.
        foreach (var job in Directory.GetDirectories(Jobs).Where(j => File.Exists(Path.Combine(j, "taken"))))
        {
            File.WriteAllText(Path.Combine(job, "over"), string.Empty);
        }

        var ct = ended.Token;
        serving = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                Put("beat", (++beats).ToString(System.Globalization.CultureInfo.InvariantCulture));
                foreach (var job in serves ? Directory.GetDirectories(Jobs) : [])
                {
                    if (await ServeAsync(job, ct) && !ComesBack)
                    {
                        return;
                    }
                }

                await Task.Delay(20, CancellationToken.None);
            }
        }, CancellationToken.None);
    }

    /// <summary>Stops it where it is, as if its container were gone. It can be started again.</summary>
    public async Task GoAwayAsync()
    {
        await ended.CancelAsync();
        if (serving is not null)
        {
            await serving;
        }

        ended.Dispose();
        ended = new CancellationTokenSource();
        serving = null;
    }

    public async ValueTask DisposeAsync()
    {
        await GoAwayAsync();
        ended.Dispose();
        UntrustedFiles.DeleteTree(WorkDir);
    }

    private void Put(string name, string text)
    {
        var part = Path.Combine(WorkDir, name + ".part");
        File.WriteAllText(part, text);
        File.Move(part, Path.Combine(WorkDir, name), overwrite: true);
    }

    private async Task<bool> ServeAsync(string job, CancellationToken ct)
    {
        try
        {
            File.Move(Path.Combine(job, "go"), Path.Combine(job, "taken"));
        }
        catch (IOException)
        {
            // Not whole yet, taken back, or done.
            return false;
        }

        Beside.Add(Directory.GetDirectories(Jobs).Length - 1);
        Scripts.Add(File.ReadAllText(Path.Combine(job, "script")));
        var given = Path.Combine(job, "in");
        Given.Add([.. Directory.GetFiles(given, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(given, f).Replace('\\', '/')).Order(StringComparer.Ordinal)]);
        File.WriteAllText(Path.Combine(job, "log"), Does(job));
        while (Endless && !File.Exists(Path.Combine(job, "stop")))
        {
            if (ct.IsCancellationRequested)
            {
                return true;
            }

            Put("beat", (++beats).ToString(System.Globalization.CultureInfo.InvariantCulture));
            await Task.Delay(20, CancellationToken.None);
        }

        if (TooMuch)
        {
            File.WriteAllText(Path.Combine(job, "too-much"), string.Empty);
        }

        if (Report is { } report)
        {
            File.WriteAllText(Path.Combine(job, "report.part"), report);
            File.Move(Path.Combine(job, "report.part"), Path.Combine(job, "report"));
        }

        if (ComesBack)
        {
            File.WriteAllText(Path.Combine(job, "over"), string.Empty);
        }

        return true;
    }
}
