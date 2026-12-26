// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a scan's workers are asked, held against a recording of it. The workers decide the products
/// from the request and the files beside it and from nothing else, so while these stay the same the
/// products of a scan do too, however the run around them is carried out.
/// </summary>
/// <remarks>
/// The recording is <c>Fixtures/scan-requests.json</c>: for each kind of run, every request in the
/// order it was made, with the size and digest of every file handed over. When a step's request is
/// changed on purpose, the test writes what it saw beside its scratch files and names the place.
/// </remarks>
public sealed class ScanRequestParityTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly JsonArray seen = [];
    private ScanBench bench = null!;

    public async ValueTask InitializeAsync()
    {
        bench = await ScanBench.StartAsync(postgres, "scanpar");
        bench.Worker.Answer = async (directory, request) =>
        {
            seen.Add(Asked(directory, request));
            await ScanBench.Answer(directory, request);
        };
    }

    public ValueTask DisposeAsync() => bench.DisposeAsync();

    [Fact]
    public async Task A_cloud()
    {
        await bench.RunAsync(await bench.SendCloudAsync());
        ShouldBeAsRecorded("cloud");
    }

    [Fact]
    public async Task A_cloud_thinned_to_a_chosen_voxel()
    {
        await bench.RunAsync(await bench.SendCloudAsync(display: new { method = "voxel", voxelCm = 5 }));
        ShouldBeAsRecorded("cloudWithVoxel");
    }

    [Fact]
    public async Task A_recording()
    {
        await bench.RunAsync(await bench.SendRecordingAsync());
        ShouldBeAsRecorded("recording");
    }

    [Fact]
    public async Task A_surface_of_a_recording()
    {
        var id = await bench.SendRecordingAsync();
        await bench.RunAsync(id);
        seen.Clear();
        await bench.AskForSurfaceAsync(id);
        await bench.RunAsync(id);
        ShouldBeAsRecorded("surface");
    }

    /// <summary>The request as written, and every other file of the job as its size and digest.</summary>
    private static JsonObject Asked(string directory, JsonElement request)
    {
        var files = new JsonObject();
        foreach (var path in Directory.GetFiles(directory).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            if (name is "request.json" or "started")
            {
                continue;
            }

            if (name == "recording.json")
            {
                // The recording's files are listed in the order of their rows' ids, which are made
                // anew in every run: which files are listed is what counts.
                var listed = JsonDocument.Parse(File.ReadAllBytes(path)).RootElement.GetProperty("files").EnumerateArray();
                files[name] = new JsonArray([.. listed.Select(f => f.GetString()).Order(StringComparer.Ordinal).Select(f => JsonValue.Create(f))]);
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            files[name] = $"{bytes.Length} {Convert.ToHexStringLower(SHA256.HashData(bytes))}";
        }

        return new JsonObject { ["request"] = JsonNode.Parse(request.GetRawText()), ["files"] = files };
    }

    private void ShouldBeAsRecorded(string run)
    {
        bench.Worker.Steps.Count.ShouldBeGreaterThan(0);
        var actual = seen.ToJsonString(Indented);
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "scan-requests.json");
        var recorded = File.Exists(fixture)
            ? (JsonNode.Parse(File.ReadAllText(fixture))![run] as JsonArray)?.ToJsonString(Indented)
            : null;
        if (actual != recorded)
        {
            var written = Path.Combine(TestScratch.Root, $"scan-requests-{run}.json");
            File.WriteAllText(written, actual);
            actual.ShouldBe(recorded, $"What the workers are asked is not what was recorded; what was seen is in {written}.");
        }
    }
}
