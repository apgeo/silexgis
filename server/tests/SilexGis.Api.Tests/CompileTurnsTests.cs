// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The turns at the compiler: never more at once than the setting and the compiler both allow, a
/// number read again as the compiler's answer changes, and a turn given back exactly once.
/// </summary>
public sealed class CompileTurnsTests
{
    private static CompileTurns Turns(int setting, ISurveyCompiler compiler) =>
        new(Options.Create(new SurveyCompilerOptions { MaxConcurrentCompiles = setting }), compiler);

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(until, what);
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_compiler_that_honours_one_holds_a_setting_of_two_to_one_turn_and_lets_the_second_in_once_it_says_two()
    {
        var compiler = new SlotsCompiler { SlotsNow = 1 };
        var turns = Turns(2, compiler);
        turns.Capacity.ShouldBe(1);

        using var first = turns.TryTake().ShouldNotBeNull();
        var second = turns.WaitAsync(CancellationToken.None);
        await Task.Delay(300);
        second.IsCompleted.ShouldBeFalse("a compiler that honours one compile was handed a second");
        turns.Waiting.ShouldBe(1);
        turns.InUse.ShouldBe(1);

        // Nobody asks and nobody gives back: the waiter itself sees that the compiler now honours two.
        compiler.SlotsNow = 2;
        turns.Capacity.ShouldBe(2);
        using var admitted = await second.WaitAsync(TimeSpan.FromSeconds(10));
        turns.InUse.ShouldBe(2);
        turns.Waiting.ShouldBe(0);
    }

    [Fact]
    public void The_setting_is_held_to_one_to_eight_and_a_compiler_that_says_nothing_honours_one()
    {
        Turns(0, new SlotsCompiler { SlotsNow = 8 }).Capacity.ShouldBe(1);
        Turns(50, new SlotsCompiler { SlotsNow = 50 }).Capacity.ShouldBe(8);
        Turns(3, new SlotsCompiler { SlotsNow = 0 }).Capacity.ShouldBe(1);
        Turns(3, new SlotsCompiler { SlotsNow = 5 }).Capacity.ShouldBe(3);
        Turns(4, new NoSurveyCompiler()).Capacity.ShouldBe(1);
    }

    [Fact]
    public void Local_mode_that_does_not_keep_compiles_apart_runs_one_whatever_the_setting()
    {
        // Neither bubblewrap nor the launcher is found, whatever this machine has installed: both are
        // named at paths that do not exist, and an existing file stands in for Therion, never run.
        var local = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                MaxConcurrentCompiles = 4,
                TherionPath = typeof(CompileTurnsTests).Assembly.Location,
                BwrapPath = Path.Combine(AppContext.BaseDirectory, "no-such-bwrap"),
                LauncherPath = Path.Combine(AppContext.BaseDirectory, "no-such-launcher"),
                AllowUnsandboxed = true,
            }),
            NullLogger<LocalSurveyCompiler>.Instance);

        local.IsolatesCompiles.ShouldBeFalse();
        Turns(4, local).Capacity.ShouldBe(1);
    }

    [Fact]
    public async Task A_cancelled_wait_takes_no_turn_and_leaves_the_queue()
    {
        var turns = Turns(1, new SlotsCompiler { SlotsNow = 1 });
        var held = turns.TryTake().ShouldNotBeNull();
        using var stop = new CancellationTokenSource();
        var waiting = turns.WaitAsync(stop.Token);
        await Eventually(() => turns.Waiting == 1, "the waiter was never counted");

        await stop.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => waiting);
        turns.Waiting.ShouldBe(0);
        turns.InUse.ShouldBe(1);

        held.Dispose();
        turns.InUse.ShouldBe(0);
        using var next = turns.TryTake().ShouldNotBeNull();
    }

    [Fact]
    public async Task A_wait_bounded_in_time_answers_nothing_once_the_time_has_passed_and_takes_no_turn()
    {
        var turns = Turns(1, new SlotsCompiler { SlotsNow = 1 });
        using var held = turns.TryTake().ShouldNotBeNull();

        (await turns.WaitAsync(TimeSpan.FromMilliseconds(200), CancellationToken.None)).ShouldBeNull();
        turns.Waiting.ShouldBe(0);
        turns.InUse.ShouldBe(1);
    }

    [Fact]
    public void Disposing_a_turn_twice_gives_one_turn_back()
    {
        var turns = Turns(2, new SlotsCompiler { SlotsNow = 2 });
        var first = turns.TryTake().ShouldNotBeNull();
        using var second = turns.TryTake().ShouldNotBeNull();
        turns.TryTake().ShouldBeNull();

        first.Dispose();
        first.Dispose();

        turns.InUse.ShouldBe(1);
    }

    [Fact]
    public async Task Waiters_are_let_in_in_the_order_they_came_and_a_lowered_number_takes_effect_as_turns_come_back()
    {
        var compiler = new SlotsCompiler { SlotsNow = 2 };
        var turns = Turns(2, compiler);
        var a = turns.TryTake().ShouldNotBeNull();
        var b = turns.TryTake().ShouldNotBeNull();
        var first = turns.WaitAsync(CancellationToken.None);
        await Eventually(() => turns.Waiting == 1, "the first waiter was never counted");
        var second = turns.WaitAsync(CancellationToken.None);
        await Eventually(() => turns.Waiting == 2, "the second waiter was never counted");

        compiler.SlotsNow = 1;
        a.Dispose();
        await Task.Delay(300);
        first.IsCompleted.ShouldBeFalse("a turn was given past the lowered number");

        b.Dispose();
        using var firstTurn = await first.WaitAsync(TimeSpan.FromSeconds(10));
        second.IsCompleted.ShouldBeFalse();
        turns.InUse.ShouldBe(1);
        firstTurn.Dispose();
        using var secondTurn = await second.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>A compiler whose number of compiles at once is the test's to change.</summary>
    private sealed class SlotsCompiler : ISurveyCompiler
    {
        public int SlotsNow { get; set; } = 1;

        public bool IsAvailable => true;

        public string? Version => "invented 1.0";

        public bool Confined => true;

        public int Slots => SlotsNow;

        public Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new InvalidOperationException("Nothing is compiled here.");
    }
}
