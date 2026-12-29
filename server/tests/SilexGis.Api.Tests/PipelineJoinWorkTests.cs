// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines.Joins;

namespace SilexGis.Api.Tests;

/// <summary>
/// One survey is read at a time, and one that is given up is counted until its thread has ended: a
/// reading that cannot be stopped costs one thread, however often it is asked for again.
/// </summary>
public sealed class PipelineJoinWorkTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);

    private readonly JoinWork work = new();

    public void Dispose() => work.Dispose();

    private static Task Seated() => Task.CompletedTask;

    [Fact]
    public async Task A_reading_given_up_keeps_its_seat_until_its_thread_has_ended_and_the_next_one_is_told_so()
    {
        using var leave = new ManualResetEventSlim();
        var told = false;
        var late = await Should.ThrowAsync<JoinRefusal>(() => work.RunAsync(
            stop =>
            {
                leave.Wait(CancellationToken.None);
                told = stop.IsCancellationRequested;
                return 1;
            },
            Seated, Short, CancellationToken.None));
        late.Code.ShouldBe(JoinCodes.TimedOut);
        work.IsFree.ShouldBeFalse();

        var began = 0;
        for (var i = 0; i < 3; i++)
        {
            (await Should.ThrowAsync<JoinRefusal>(() => work.RunAsync(
                _ => Interlocked.Increment(ref began), () => Task.FromResult(Interlocked.Increment(ref began)), Short, CancellationToken.None)))
                .Code.ShouldBe(JoinCodes.Busy);
        }

        began.ShouldBe(0);
        leave.Set();

        // The seat is free once that thread is through, which was told to stop.
        (await work.RunAsync(_ => told, Seated, Long, CancellationToken.None)).ShouldBeTrue();
        work.IsFree.ShouldBeTrue();
    }

    [Fact]
    public async Task Readings_asked_for_at_once_are_made_one_after_the_other()
    {
        var (now, most) = (0, 0);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => work.RunAsync(
            _ =>
            {
                most = Math.Max(most, Interlocked.Increment(ref now));
                Thread.Sleep(5);
                return Interlocked.Decrement(ref now);
            },
            Seated, Long, CancellationToken.None)));

        most.ShouldBe(1);
    }

    [Fact]
    public async Task A_reading_that_fails_or_never_begins_gives_the_seat_back()
    {
        await Should.ThrowAsync<InvalidDataException>(() => work.RunAsync<int>(_ => throw new InvalidDataException(), Seated, Long, CancellationToken.None));
        work.IsFree.ShouldBeTrue();
        var read = false;
        await Should.ThrowAsync<TimeZoneNotFoundException>(() => work.RunAsync(
            _ => read = true, () => throw new TimeZoneNotFoundException(), Long, CancellationToken.None));
        work.IsFree.ShouldBeTrue();
        read.ShouldBeFalse();
    }
}
