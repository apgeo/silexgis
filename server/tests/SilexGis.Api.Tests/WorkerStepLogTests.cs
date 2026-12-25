// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>A step's log on its way from a build worker to the server: in pieces a message can carry, bounded, none twice.</summary>
public sealed class WorkerStepLogTests
{
    [Fact]
    public void Text_keeps_its_order_and_the_side_that_wrote_it()
    {
        var log = new WorkerStepLog();
        log.Write(StepLogStreams.Engine, "one\n");
        log.Write(StepLogStreams.Tool, "two\n");
        log.Write(StepLogStreams.Tool, "three\n");
        log.Write(StepLogStreams.Engine, "");

        var piece = log.Next().ShouldNotBeNull();

        piece.Offset.ShouldBe(0);
        piece.Parts.ShouldBe([new WorkerLogPart("engine", "one\n"), new WorkerLogPart("tool", "two\nthree\n")]);
        log.Acknowledge(piece);
        log.IsEmpty.ShouldBeTrue();
        log.Next().ShouldBeNull();
    }

    [Fact]
    public void A_piece_that_was_not_acknowledged_is_handed_out_again_unchanged()
    {
        var log = new WorkerStepLog();
        log.Write(StepLogStreams.Tool, "first");
        var piece = log.Next();
        log.Write(StepLogStreams.Tool, "second");

        log.Next().ShouldBe(piece);
        log.IsEmpty.ShouldBeFalse();

        log.Acknowledge(piece!);
        var next = log.Next().ShouldNotBeNull();
        (next.Offset, next.Parts.Single().Text).ShouldBe((5L, "second"));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("ă")]
    [InlineData("\u0001")]
    [InlineData("😀")]
    [InlineData("\"\\")]
    public void Every_piece_fits_the_message_that_carries_it(string character)
    {
        var text = string.Concat(Enumerable.Repeat(character, 300_000 / character.Length));
        var log = new WorkerStepLog(4 * 1024 * 1024);
        log.Write(StepLogStreams.Tool, text);

        var arrived = new StringBuilder();
        while (log.Next() is { } piece)
        {
            piece.ByteCount.ShouldBeInRange(1, WorkerProtocol.MaxLogPieceBytes);
            var message = WorkerProtocol.ToJson(new WorkerHeartbeat(1, WorkerProtocol.PhaseUploading, new WorkerProgress(0.123456789, "compile.calculating"), piece));
            Encoding.UTF8.GetByteCount(message).ShouldBeLessThanOrEqualTo(WorkerProtocol.MaxHeartbeatBytes);
            arrived.Append(string.Concat(piece.Parts.Select(p => p.Text)));
            log.Acknowledge(piece);
        }

        (arrived.ToString() == text).ShouldBeTrue();
    }

    [Fact]
    public void A_log_nobody_takes_keeps_its_end_and_says_how_much_is_missing()
    {
        var log = new WorkerStepLog(1000);
        for (var i = 0; i < 100; i++)
        {
            log.Write(StepLogStreams.Tool, $"line {i:000} ăăăăăăăă\n");
        }

        var parts = new List<WorkerLogPart>();
        while (log.Next() is { } piece)
        {
            parts.AddRange(piece.Parts);
            log.Acknowledge(piece);
        }

        parts[0].Stream.ShouldBe("engine");
        var kept = string.Concat(parts.Skip(1).Select(p => p.Text));
        var bytes = Encoding.UTF8.GetByteCount(kept);
        bytes.ShouldBeInRange(980, 1000);
        // What is kept and what is said to be missing are all that was written: a hundred lines of 26 bytes.
        parts[0].Text.ShouldContain($"[{2600 - bytes} bytes");
        kept.ShouldEndWith("line 099 ăăăăăăăă\n");
    }

    [Fact]
    public void Half_a_character_does_not_make_the_two_sides_count_differently()
    {
        var log = new WorkerStepLog();
        log.Write(StepLogStreams.Tool, "a\ud83d");

        var piece = log.Next()!;

        WorkerProtocol.Parse<WorkerHeartbeat>(WorkerProtocol.ToJson(new WorkerHeartbeat(1, "running", null, piece)))!.Log!.ByteCount.ShouldBe(piece.ByteCount);
    }
}
