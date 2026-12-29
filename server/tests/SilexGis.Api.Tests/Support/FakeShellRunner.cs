// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Files;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stands in for the command runner's container: takes the jobs the application leaves in the shared
/// folder and answers them as the test says, through the same files. It runs no command.
/// </summary>
public sealed class FakeShellRunner : IAsyncDisposable
{
    public static readonly string Image = $"docker.io/invented/tools@sha256:{new string('a', 64)}";

    private readonly CancellationTokenSource ended = new();
    private Task? serving;

    public FakeShellRunner(string root)
    {
        WorkDir = Path.Combine(root, "shell-work");
        Directory.CreateDirectory(Path.Combine(WorkDir, "jobs"));
    }

    public string WorkDir { get; }

    /// <summary>What the commands do, given the job's folder: writes under <c>run/out</c>, answers what they print.</summary>
    public Func<string, string> Does { get; set; } = _ => string.Empty;

    /// <summary>The launcher's report, or null to go away without one.</summary>
    public string? Report { get; set; } = Ended(0);

    /// <summary>The scripts it was handed, in order.</summary>
    public List<string> Scripts { get; } = [];

    /// <summary>The names of the files each job was given.</summary>
    public List<IReadOnlyList<string>> Given { get; } = [];

    public static string Ended(int exitCode, string? killedBy = null, int left = 0) =>
        $$"""{"started":true,"killedBy":{{(killedBy is null ? "null" : $"\"{killedBy}\"")}},"leftoversRemaining":{{left}},"exitCode":{{exitCode}}}""";

    public IReadOnlyDictionary<string, string?> Settings(string name = "tools") => new Dictionary<string, string?>
    {
        ["Pipeline:ShellImages:0:Name"] = name,
        ["Pipeline:ShellImages:0:Image"] = Image,
        ["Pipeline:ShellImages:0:WorkDir"] = WorkDir,
    };

    public void Ready(string? image = null, int landlock = 6, string start = "1") => File.WriteAllText(
        Path.Combine(WorkDir, "ready.json"),
        $$"""{"schema":"silexgis/shell-runner@1","image":"{{image ?? Image}}","landlockAbi":{{landlock}},"start":"{{start}}"}""");

    public void Start()
    {
        Ready();
        serving = Task.Run(async () =>
        {
            while (!ended.IsCancellationRequested)
            {
                File.SetLastWriteTimeUtc(Path.Combine(WorkDir, "ready.json"), DateTime.UtcNow);
                foreach (var job in Directory.GetDirectories(Path.Combine(WorkDir, "jobs")))
                {
                    if (File.Exists(Path.Combine(job, "go")) && !File.Exists(Path.Combine(job, "taken")))
                    {
                        Serve(job);
                    }
                }

                await Task.Delay(20);
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        await ended.CancelAsync();
        if (serving is not null)
        {
            await serving;
        }

        ended.Dispose();
        UntrustedFiles.DeleteTree(WorkDir);
    }

    private void Serve(string job)
    {
        File.WriteAllText(Path.Combine(job, "taken"), string.Empty);
        Scripts.Add(File.ReadAllText(Path.Combine(job, "script")));
        var given = Path.Combine(job, "in");
        Given.Add([.. Directory.GetFiles(given, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(given, f).Replace('\\', '/')).Order(StringComparer.Ordinal)]);
        File.WriteAllText(Path.Combine(job, "log"), Does(job));
        if (Report is { } report)
        {
            File.WriteAllText(Path.Combine(job, "report.part"), report);
            File.Move(Path.Combine(job, "report.part"), Path.Combine(job, "report"));
        }
    }
}
