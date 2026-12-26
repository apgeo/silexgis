// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using Shouldly;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stands in for the point-cloud worker by being the far side of the hand-off directory: it
/// takes a job the way the worker does — <c>started</c> written, then whatever the test's answer
/// leaves beside the request — and writes nothing else. A test with no answer set is a worker
/// that never comes.
/// </summary>
internal sealed class CannedScanWorker : IAsyncDisposable
{
    private readonly string jobsRoot;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task watching;
    private int taken;
    private HeldStep? holding;

    /// <summary>What to do with a job: the directory and the request as written. Null ignores every job.</summary>
    public Func<string, JsonElement, Task>? Answer { get; set; }

    /// <summary>How many jobs this worker has taken.</summary>
    public int Taken => Volatile.Read(ref taken);

    /// <summary>The step of every job taken, in order.</summary>
    public List<string> Steps { get; } = [];

    /// <summary>The request of every job taken, in order, as written.</summary>
    public List<JsonElement> Requests { get; } = [];

    public CannedScanWorker(string handoffRoot)
    {
        jobsRoot = Path.Combine(handoffRoot, "jobs");
        Directory.CreateDirectory(jobsRoot);
        watching = Task.Run(async () =>
        {
            while (!stopping.IsCancellationRequested)
            {
                if (Answer is { } answer)
                {
                    foreach (var directory in Directory.GetDirectories(jobsRoot))
                    {
                        var request = Path.Combine(directory, "request.json");
                        if (!File.Exists(request)
                            || File.Exists(Path.Combine(directory, "result.json"))
                            || File.Exists(Path.Combine(directory, "started")))
                        {
                            continue;
                        }

                        File.WriteAllText(Path.Combine(directory, "started"), "now");
                        using var document = JsonDocument.Parse(File.ReadAllBytes(request));
                        Interlocked.Increment(ref taken);
                        lock (Steps)
                        {
                            Steps.Add(document.RootElement.GetProperty("step").GetString()!);
                            Requests.Add(document.RootElement.Clone());
                        }

                        if (await LetGoAsync(directory, Steps[^1]))
                        {
                            await answer(directory, document.RootElement.Clone());
                        }
                    }
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(25), stopping.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });
    }

    /// <summary>
    /// Has the next job of a step taken and then not answered until the test lets it go, so that
    /// something can happen to the application in between. A job called off meanwhile is answered as
    /// cancelled, as the worker answers one.
    /// </summary>
    public HeldStep Hold(string stepId)
    {
        var held = new HeldStep(stepId);
        Volatile.Write(ref holding, held);
        return held;
    }

    // Whether the job is still to be answered: not when it was called off or taken away while it was
    // held, nor when the test is over.
    private async Task<bool> LetGoAsync(string directory, string stepId)
    {
        if (Volatile.Read(ref holding) is not { } held || held.StepId != stepId)
        {
            return true;
        }

        Volatile.Write(ref holding, null);
        held.Taken(directory);
        while (!held.Released)
        {
            if (stopping.IsCancellationRequested || !Directory.Exists(directory))
            {
                return false;
            }

            if (File.Exists(Path.Combine(directory, "cancel")))
            {
                Finish(directory, "cancelled", [], reason: "the step was called off");
                held.CalledOff();
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), CancellationToken.None);
        }

        return true;
    }

    /// <summary>One job a canned worker has taken and holds.</summary>
    public sealed class HeldStep(string stepId)
    {
        private readonly TaskCompletionSource<string> reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool released;
        private volatile bool calledOff;

        public string StepId { get; } = stepId;

        /// <summary>The job's directory, once the worker has taken it.</summary>
        public Task<string> Reached => reached.Task.WaitAsync(TimeSpan.FromSeconds(60));

        public bool Released => released;

        /// <summary>Whether the application called the job off while it was held.</summary>
        public bool WasCalledOff => calledOff;

        /// <summary>Lets the worker answer.</summary>
        public void Release() => released = true;

        /// <summary>Lets the worker answer, and waits until the answer is there to be read.</summary>
        public async Task AnsweredAsync()
        {
            Release();
            var result = Path.Combine(await Reached, "result.json");
            for (var waited = 0; !File.Exists(result); waited++)
            {
                waited.ShouldBeLessThan(500, "the worker did not answer");
                await Task.Delay(20);
            }
        }

        internal void Taken(string directory) => reached.TrySetResult(directory);

        internal void CalledOff() => calledOff = true;
    }

    /// <summary>Writes the capabilities file the application reads to know a worker is there.</summary>
    public static void Announce(string handoffRoot, params string[] stepIds)
    {
        Directory.CreateDirectory(handoffRoot);
        var steps = stepIds.Select(id => new { id, tool = id.StartsWith("py3dtiles", StringComparison.Ordinal) ? "py3dtiles" : id.StartsWith("hdmapping", StringComparison.Ordinal) ? "hdmapping" : "laspy", version = "test-1.0" });
        File.WriteAllText(Path.Combine(handoffRoot, "capabilities.json"), JsonSerializer.Serialize(new { worker = "canned", steps }));
    }

    /// <summary>
    /// Answers the plan-and-profile step as the worker does: a one-pixel PNG for the top view, and
    /// one for the profile when the request hands over a centreline, with the figures a legend needs.
    /// </summary>
    public static void Pictures(string directory, JsonElement request)
    {
        var inputs = request.GetProperty("inputs");
        File.Exists(Path.Combine(directory, inputs.GetProperty("pointCloudLaz").GetString()!)).ShouldBeTrue();
        var withLine = inputs.TryGetProperty("centreline", out var line);
        var outputs = new List<object> { Output(directory, "planImage", "plan.png", OnePixelPng) };
        if (withLine)
        {
            File.Exists(Path.Combine(directory, line.GetString()!)).ShouldBeTrue();
            outputs.Add(Output(directory, "profileImage", "profile.png", OnePixelPng));
        }

        Finish(
            directory, "ok", [.. outputs],
            new
            {
                pixelM = 0.05,
                askedPixelM = 0.05,
                colourBy = "height",
                valueLow = 0.0,
                valueHigh = 3.5,
                plan = new { width = 1, height = 1 },
                profile = withLine ? new { width = 1, height = 1, pixelM = 0.05, lengthM = 50.0 } : null,
            },
            tool: "numpy", toolVersion: "2.3.5");
    }

    // A valid 1×1 opaque RGBA PNG.
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>Writes one product into the job directory and answers how the result should name it.</summary>
    public static object Output(string directory, string kind, string file, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(directory, file), bytes);
        return new { kind, file, sizeBytes = bytes.LongLength, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
    }

    /// <summary>Writes the result the way the worker does: under a temporary name, then renamed into place.</summary>
    public static void Finish(string directory, string status, object[] outputs, object? data = null, string reason = "", string tool = "laspy", string toolVersion = "test-1.0", double seconds = 1.5)
    {
        var result = new
        {
            status,
            reason,
            outputs,
            tool,
            toolVersion,
            seconds,
            logTail = new[] { "line one", "line two" },
            data = data ?? new { },
        };
        var part = Path.Combine(directory, "result.json.part");
        File.WriteAllText(part, JsonSerializer.Serialize(result));
        File.Move(part, Path.Combine(directory, "result.json"), overwrite: true);
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        try
        {
            await watching;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
        }

        stopping.Dispose();
    }
}
