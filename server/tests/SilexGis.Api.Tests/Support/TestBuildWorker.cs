// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A build worker inside a test: it speaks to the application over HTTP and runs what it is given
/// with the application's own compile runner over a stand-in compiler, in a folder of its own. One
/// call at a time, as the test says, so that a test can leave out any of them.
/// </summary>
internal sealed class TestBuildWorker : IDisposable
{
    private readonly PipelineRightsWorld world;
    private readonly ISurveyCompiler compiler;

    public TestBuildWorker(PipelineRightsWorld world, string token, ISurveyCompiler? compiler = null)
    {
        this.world = world;
        this.compiler = compiler ?? new FakeSurveyCompiler { Environment = "invented-environment" };
        Client = new WorkerRoutes(world, token);
        var step = Client.Announcement["steps"]![0]!;
        step["toolVersion"] = this.compiler.Version;
        step["toolEnvironment"] = this.compiler.Environment;
    }

    public WorkerRoutes Client { get; }

    /// <summary>Asks for a step for as long as one may take to come here, and shows itself for it.</summary>
    public async Task<WorkerRoutes.Held> TakeAsync()
    {
        var held = await ClaimAsync();
        (await Client.BeatAsync(held)).IsSuccessStatusCode.ShouldBeTrue();
        return held;
    }

    /// <summary>Asks for a step until there is one.</summary>
    public async Task<WorkerRoutes.Held> ClaimAsync()
    {
        for (var time = 0; time < 4; time++)
        {
            if (await Client.ClaimAsync(waitSeconds: 20) is { } held)
            {
                return held;
            }
        }

        throw new TimeoutException("No step was offered.");
    }

    /// <summary>Runs a step it holds: fetches what it reads, compiles, uploads what that made and says so.</summary>
    /// <param name="before">Called when all is uploaded and nothing said yet.</param>
    public async Task BuildAsync(WorkerRoutes.Held task, Func<Task>? before = null)
    {
        var request = task.Offer.GetProperty("request").Deserialize<StepRequest>(JsonSerializerOptions.Web)!;
        var folders = StepFolders.For(Path.Combine(world.FilesRoot, "a-workers-own", task.Id.ToString("N")), request.AttemptId);
        foreach (var folder in new[] { folders.Control, folders.Input, folders.Output })
        {
            Directory.CreateDirectory(folder);
        }

        foreach (var input in task.Offer.GetProperty("inputs").EnumerateArray())
        {
            using var response = await Client.InputAsync(task, input.GetProperty("sha256").GetString()!);
            response.IsSuccessStatusCode.ShouldBeTrue();
            var place = Path.Combine([folders.Root, .. input.GetProperty("path").GetString()!.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            await File.WriteAllBytesAsync(place, await response.Content.ReadAsByteArrayAsync());
        }

        var services = world.Factory.Services;
        var runner = ActivatorUtilities.CreateInstance<TherionCompileStepRunner>(
            services, compiler, ActivatorUtilities.CreateInstance<CompileTurns>(services, compiler));
        var log = new Lines();
        var execution = await runner.DispatchAsync(new StepInvocation(request, folders, log, new Progress<StepProgress>()), CancellationToken.None);
        var outcome = await execution.Completion;
        foreach (var file in Directory.GetFiles(folders.Output, "*", SearchOption.AllDirectories).OrderBy(f => new FileInfo(f).Length))
        {
            var path = Path.GetRelativePath(folders.Output, file).Replace('\\', '/');
            if (!StepContract.IsEngineFile(path))
            {
                var bytes = await File.ReadAllBytesAsync(file);
                using var put = await Client.PutAsync(
                    task, path, new ByteArrayContent(bytes), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
                put.IsSuccessStatusCode.ShouldBeTrue(await put.Content.ReadAsStringAsync());
            }
        }

        // What the runner wrote last is sent before the end is told, as the program does.
        log.Written.Add(("engine", "The worker's own last line.\n"));
        using (var beat = await Client.BeatAsync(task, 0, [.. log.Written]))
        {
            beat.IsSuccessStatusCode.ShouldBeTrue(await beat.Content.ReadAsStringAsync());
        }

        if (before is not null)
        {
            await before();
        }

        using var complete = await Client.CompleteAsync(
            task, outcome.Result is { } result ? JsonNode.Parse(StepContract.ToJson(result)) : null, outcome.ExitCode);
        complete.IsSuccessStatusCode.ShouldBeTrue(await complete.Content.ReadAsStringAsync());
    }

    public void Dispose() => Client.Dispose();

    private sealed class Lines : IStepLogSink
    {
        public List<(string Stream, string Text)> Written { get; } = [];

        public void Write(int stream, string text)
        {
            lock (Written)
            {
                Written.Add((stream == StepLogStreams.Tool ? WorkerProtocol.StreamTool : WorkerProtocol.StreamEngine, text));
            }
        }
    }
}

/// <summary>A compiler that is there or not as the test says at the moment: this installation's own.</summary>
internal sealed class SwitchedCompiler(FakeSurveyCompiler inner) : ISurveyCompiler
{
    public bool IsAvailable { get; set; } = true;

    public bool Confined { get; set; } = true;

    public string? Version => inner.Version;

    public string? Environment => inner.Environment;

    public int Calls => inner.Calls;

    /// <summary>Waited for by each compile before it does anything; nothing unless given.</summary>
    public Func<CancellationToken, Task>? Before { get; set; }

    public async Task<SurveyCompileResult> CompileAsync(
        SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
    {
        if (Before is { } before)
        {
            await before(ct);
        }

        return await inner.CompileAsync(request, progress, ct);
    }
}
