// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// The sweep of the folder a compile service and the application share: a stale run directory goes
/// only once the service confirms nothing compiles in it, a running attempt's and a fresh one stay
/// unasked, a link goes without being followed, and a name that is not a run's is left alone. The
/// folders are invented.
/// </summary>
public sealed class PipelineSharedSweepTests : IDisposable
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-sharedsweep-{Guid.NewGuid():N}");
    private readonly string shared;
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    private readonly List<Guid> asked = [];

    public PipelineSharedSweepTests() => shared = Directory.CreateDirectory(Path.Combine(root, "path")).FullName;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_stale_run_goes_only_once_the_service_confirms_it_ended()
    {
        var confirmed = Run(stale: true);
        var unconfirmed = Run(stale: true);

        await SweepAsync(new HashSet<string>(), run => run == confirmed);

        Directory.Exists(Place(confirmed)).ShouldBeFalse();
        Directory.Exists(Place(unconfirmed)).ShouldBeTrue();
        File.Exists(Path.Combine(Place(unconfirmed), "project", "cave.th")).ShouldBeTrue();
        asked.Order().ShouldBe(new[] { confirmed, unconfirmed }.Order());
    }

    [Fact]
    public async Task A_running_attempts_run_and_a_fresh_one_stay_without_the_service_being_asked()
    {
        var running = Run(stale: true);
        var fresh = Run(stale: false);

        await SweepAsync(new HashSet<string>(StringComparer.Ordinal) { running.ToString("N") }, _ => true);

        Directory.Exists(Place(running)).ShouldBeTrue();
        Directory.Exists(Place(fresh)).ShouldBeTrue();
        asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_link_in_the_shared_folder_is_removed_and_not_followed()
    {
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "invented");
        Directory.SetLastWriteTimeUtc(outside, Old);
        var name = Guid.NewGuid().ToString("N");
        var link = Path.Combine(shared, name);
        Directory.CreateSymbolicLink(link, outside);
        File.SetLastWriteTimeUtc(link, Old);

        await SweepAsync(new HashSet<string>(), _ => true);

        Path.Exists(link).ShouldBeFalse();
        new FileInfo(link).LinkTarget.ShouldBeNull();
        File.Exists(Path.Combine(outside, "keep.txt")).ShouldBeTrue();
        asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_name_that_is_not_a_runs_is_left_alone_and_not_asked_about()
    {
        var other = Directory.CreateDirectory(Path.Combine(shared, "not-a-run")).FullName;
        var upper = Directory.CreateDirectory(Path.Combine(shared, Guid.NewGuid().ToString("N").ToUpperInvariant())).FullName;
        Directory.SetLastWriteTimeUtc(other, Old);
        Directory.SetLastWriteTimeUtc(upper, Old);

        await SweepAsync(new HashSet<string>(), _ => true);

        Directory.Exists(other).ShouldBeTrue();
        Directory.Exists(upper).ShouldBeTrue();
        asked.ShouldBeEmpty();
    }

    private DateTime Old => now.UtcDateTime - StaleAfter - TimeSpan.FromMinutes(5);

    private string Place(Guid run) => Path.Combine(shared, run.ToString("N"));

    private Guid Run(bool stale)
    {
        var run = Guid.NewGuid();
        var project = Directory.CreateDirectory(Path.Combine(Place(run), "project")).FullName;
        File.WriteAllText(Path.Combine(project, "cave.th"), "survey invented\nendsurvey\n");
        if (stale)
        {
            Directory.SetLastWriteTimeUtc(Place(run), Old);
        }

        return run;
    }

    private Task SweepAsync(IReadOnlySet<string> keep, Func<Guid, bool> confirms) =>
        PipelineWork.SweepSharedAsync(shared, keep, StaleAfter, now, (run, _) =>
        {
            asked.Add(run);
            return Task.FromResult(confirms(run));
        }, CancellationToken.None);
}
