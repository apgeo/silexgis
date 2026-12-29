// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>The directory a build worker's process works in: whose it is, and what is cleared when.</summary>
public sealed class WorkerTaskFolderTests : IDisposable
{
    private static readonly TimeSpan Age = TimeSpan.FromHours(2);

    private readonly string work = WorkerStage.NewWork();
    private readonly TestTimeProvider clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => Directory.Delete(work, recursive: true);

    [Fact]
    public async Task What_a_running_process_holds_is_left_alone_at_any_age()
    {
        using var first = Open();
        var task = first.Make(Guid.NewGuid());
        clock.Now += TimeSpan.FromDays(30);

        using var second = Open();
        (await second.SweepAsync(CancellationToken.None)).ShouldBeEmpty();

        Directory.Exists(task.Input).ShouldBeTrue();
        second.Root.ShouldNotBe(first.Root);
    }

    [Fact]
    public async Task A_settled_task_of_a_process_that_ended_is_cleared_at_once_and_an_unsettled_one_when_it_is_old()
    {
        var ended = Open();
        var settled = ended.Make(Guid.NewGuid());
        var unsettled = ended.Make(Guid.NewGuid());
        ended.KeepUnsettled(unsettled);
        ended.Dispose();

        using var next = Open();
        await next.SweepAsync(CancellationToken.None);
        Directory.Exists(settled.Root).ShouldBeFalse();
        Directory.Exists(unsettled.Root).ShouldBeTrue();

        clock.Now += Age - TimeSpan.FromMinutes(1);
        await next.SweepAsync(CancellationToken.None);
        Directory.Exists(unsettled.Root).ShouldBeTrue();

        clock.Now += TimeSpan.FromMinutes(2);
        await next.SweepAsync(CancellationToken.None);
        Directory.Exists(ended.Root).ShouldBeFalse();
    }

    [Fact]
    public async Task The_date_of_a_mark_set_back_by_what_still_runs_makes_no_task_old()
    {
        using var folder = Open();
        var task = folder.Make(Guid.NewGuid());
        folder.KeepUnsettled(task);
        File.SetLastWriteTimeUtc(task.Root + WorkerTaskFolder.UnsettledSuffix, DateTime.UnixEpoch);

        await folder.SweepAsync(CancellationToken.None);

        Directory.Exists(task.Root).ShouldBeTrue();
    }

    [Fact]
    public async Task Its_own_unsettled_task_is_cleared_once_it_is_old()
    {
        using var folder = Open();
        var task = folder.Make(Guid.NewGuid());
        folder.KeepUnsettled(task);

        await folder.SweepAsync(CancellationToken.None);
        Directory.Exists(task.Root).ShouldBeTrue();

        clock.Now += Age + TimeSpan.FromMinutes(1);
        await folder.SweepAsync(CancellationToken.None);
        Directory.Exists(task.Root).ShouldBeFalse();
        Directory.Exists(folder.Root).ShouldBeTrue();
    }

    [Fact]
    public async Task The_mark_of_an_unsettled_task_is_beside_its_folder_where_nothing_of_the_step_can_be_in_its_way()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A link needs a right on Windows that a test does not have.");
            return;
        }

        // What a step left behind: a link of the mark's old name, to a file that is not the step's.
        var victim = Path.Combine(work, "invented-elsewhere");
        File.WriteAllText(victim, "as it was");
        using var folder = Open();
        var task = folder.Make(Guid.NewGuid());
        File.CreateSymbolicLink(Path.Combine(task.Root, "unsettled"), victim);

        folder.KeepUnsettled(task);

        File.ReadAllText(victim).ShouldBe("as it was");
        await folder.SweepAsync(CancellationToken.None);
        Directory.Exists(task.Root).ShouldBeTrue();

        clock.Now += Age + TimeSpan.FromMinutes(1);
        await folder.SweepAsync(CancellationToken.None);
        Directory.GetFileSystemEntries(folder.Root).Select(Path.GetFileName).ShouldBe([WorkerTaskFolder.LockFile]);
        File.ReadAllText(victim).ShouldBe("as it was");
    }

    [Fact]
    public async Task Only_directories_of_workers_are_touched()
    {
        Directory.CreateDirectory(Path.Combine(work, "somebody-elses"));
        Directory.CreateDirectory(Path.Combine(work, "p-notone"));
        using var folder = Open();
        clock.Now += TimeSpan.FromDays(30);

        await folder.SweepAsync(CancellationToken.None);

        Directory.GetDirectories(work).Length.ShouldBe(3);
    }

    [Fact]
    public async Task One_that_is_just_being_made_is_not_taken_for_one_that_ended()
    {
        // Made and not yet locked: what a second process sees of the first between the two.
        var starting = Path.Combine(work, "p-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(starting);
        using var folder = Open();

        await folder.SweepAsync(CancellationToken.None);
        Directory.Exists(starting).ShouldBeTrue();

        clock.Now += TimeSpan.FromMinutes(5);
        await folder.SweepAsync(CancellationToken.None);
        Directory.Exists(starting).ShouldBeFalse();
    }

    [Fact]
    public async Task A_link_where_a_workers_directory_should_be_is_not_followed()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A link needs a right on Windows that a test does not have.");
            return;
        }

        var elsewhere = Directory.CreateDirectory(Path.Combine(work, "elsewhere", "task")).Parent!.FullName;
        Directory.CreateSymbolicLink(Path.Combine(work, "p-" + Guid.NewGuid().ToString("N")), elsewhere);
        using var folder = Open();
        clock.Now += TimeSpan.FromDays(30);

        await folder.SweepAsync(CancellationToken.None);

        Directory.Exists(Path.Combine(elsewhere, "task")).ShouldBeTrue();
    }

    [Fact]
    public void Nobody_else_of_the_machine_can_read_it()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no such mode.");
            return;
        }

        using var folder = Open();

        File.GetUnixFileMode(folder.Root).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void Its_directory_goes_with_the_process_unless_something_may_still_work_in_it()
    {
        var folder = Open();
        folder.Remove(folder.Make(Guid.NewGuid()));
        folder.Dispose();
        Directory.Exists(folder.Root).ShouldBeFalse();

        folder = Open();
        folder.KeepUnsettled(folder.Make(Guid.NewGuid()));
        folder.Dispose();
        Directory.Exists(folder.Root).ShouldBeTrue();
    }

    private WorkerTaskFolder Open() => WorkerTaskFolder.Open(work, Age, clock, NullLogger<WorkerTaskFolder>.Instance);
}
