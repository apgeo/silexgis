// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The proof that the reading lists what a compile reads and nothing it does not: each file of a
/// fixture is taken away in turn and the fixture compiled with the real Therion, and the compile
/// changes exactly when the reading listed the file. A file the reading missed changes the compile
/// unlisted; a file it listed for nothing leaves the compile as it was.
/// </summary>
/// <remarks>
/// <para>
/// Every fixture is invented, and each one needs a rule of the reading that no other rule makes up
/// for, so that the reading without that rule leaves a file unlisted whose absence changes the
/// compile:
/// </para>
/// <list type="bullet">
/// <item><c>proof-source-dirs</c> — a data file's name found only from the directory of a configuration the main one inputs, which sources the data file.</item>
/// <item><c>proof-source-late</c> — the same, but the data file is sourced, and read, before the configuration whose directory finds its input: a directory found late counts for every text read before it.</item>
/// <item><c>proof-brackets</c> — a name with a space, quoted in brackets.</item>
/// <item><c>proof-wide-space</c> — a name holding an ideographic space, unquoted, which Therion does not split at.</item>
/// <item><c>proof-directory</c> — a TeX input whose path is put together from a macro naming a directory and one naming the file, so only the directory word finds it; and two TeX inputs whose names end at a comment and at a control sequence.</item>
/// <item><c>proof-every-match</c> — a configuration below the root whose <c>source</c> Therion reads from the root first, while a file of the same name beside the configuration is read through another file: the first directory that answers is not the one Therion read.</item>
/// <item><c>proof-ini-source-path</c> — a top-level <c>therion.ini</c> whose own search path finds a file: the reading ends incomplete, and the proof shows the compile needs both files.</item>
/// <item><c>reader-basic</c> and <c>nested</c> — the shape of a small project, and one file for each Therion command that names a file.</item>
/// </list>
/// <para>
/// A compile is the pipeline's own build of the fixture and, for a fixture whose own exports use its
/// own layout, the fixture's configuration as its authors compile it: its map image, colour profile
/// and TeX are read only there.
/// </para>
/// </remarks>
public sealed class TherionReaderProofTests : IDisposable
{
    private static readonly TimeSpan CompileTimeout = TimeSpan.FromMinutes(3);

    private static readonly string[] ModelOnly = ["lox"];

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-readerproof-{Guid.NewGuid():N}");

    public void Dispose() => ProofCompile.Delete(root);

    [TherionFact]
    public Task A_name_is_looked_for_from_the_directory_of_every_configuration_that_sources() =>
        ProveAsync("proof-source-dirs", "thconfig", ModelOnly, own: false);

    [TherionFact]
    public Task A_sourcing_directory_found_after_a_text_was_read_is_looked_in_for_that_texts_names() =>
        ProveAsync("proof-source-late", "thconfig", ModelOnly, own: false);

    [TherionFact]
    public Task A_name_quoted_in_brackets_is_one_name() => ProveAsync("proof-brackets", "thconfig", ModelOnly, own: false);

    [TherionFact]
    public Task A_name_holding_a_space_above_U_0020_is_one_name() => ProveAsync("proof-wide-space", "thconfig", ModelOnly, own: false);

    [TherionFact]
    public Task A_word_naming_a_directory_takes_every_file_under_it_and_a_TeX_name_ends_at_a_comment_or_a_control_sequence() =>
        ProveAsync("proof-directory", "thconfig", ModelOnly, own: true);

    [TherionFact]
    public Task Every_directory_that_finds_a_name_is_taken_not_the_first() =>
        ProveAsync("proof-every-match", "cfg/thconfig", ModelOnly, own: false);

    [TherionFact]
    public Task What_the_reader_lists_is_what_the_compile_reads_for_the_basic_project() =>
        ProveAsync("reader-basic", "spike.thconfig", SurveyOutputs.Defaults, own: false);

    // Therion reads a scrap's sketch through ImageMagick; where it is not installed, the sketch is
    // listed and changes nothing. A file listed for nothing costs a compile, never a stale drawing.
    [TherionFact]
    public Task What_the_reader_lists_is_what_the_compile_reads_for_the_nested_project() =>
        ProveAsync("nested", "thconfig", SurveyOutputs.Defaults, own: true, listedForNothingHere: ["sketches/s1.png"]);

    [TherionFact]
    public async Task A_top_level_therion_ini_with_a_search_path_of_its_own_ends_the_reading_incomplete_and_is_needed()
    {
        var entries = Entries("proof-ini-source-path");
        var reading = await InputsReading.ReadAsync(Path.Combine(root, "reading"), entries, InputsReading.Parameters("thconfig", ModelOnly));
        reading.Parsed.GetProperty("complete").GetBoolean().ShouldBeFalse(reading.Log);
        reading.Parsed.GetProperty("reason").GetString().ShouldBe(TherionInputs.SearchPath);

        // The other rules alone would call the reading complete without the file the ini's path finds.
        var withoutIni = MentionReader.Walk(
            new MentionIndex(entries.Select(e => e.Name).Where(n => n != MentionReader.TherionIni)),
            "thconfig",
            path => new MentionFile(MentionFileKind.Text, entries.Single(e => e.Name == path).Bytes),
            MentionBudget.Default,
            CancellationToken.None);
        withoutIni.Complete.ShouldBeTrue();
        withoutIni.Files.ShouldNotContain("libb/shared.th");

        var whole = await CompileAsync("whole", entries, "thconfig", ModelOnly, own: false);
        whole.Build.Clean.ShouldBeTrue(whole.Build.Log);
        foreach (var needed in new[] { MentionReader.TherionIni, "libb/shared.th" })
        {
            var without = await CompileAsync("without-" + needed.Replace('/', '-'), entries.Where(e => e.Name != needed), "thconfig", ModelOnly, own: false);
            without.SameAs(whole).ShouldBeFalse($"{needed} changes nothing");
        }
    }

    /// <summary>
    /// Reads the fixture, compiles it whole, and then once without each of its files: the compile
    /// must change exactly when the file is listed. <paramref name="listedForNothingHere"/> names files
    /// that are listed and read only through a program this machine may not have; a file the reading
    /// leaves out is never excused.
    /// </summary>
    private async Task ProveAsync(
        string fixture, string thconfig, IReadOnlyList<string> outputs, bool own, IReadOnlyCollection<string>? listedForNothingHere = null)
    {
        var entries = Entries(fixture);
        var reading = await InputsReading.ReadAsync(Path.Combine(root, "reading"), entries, InputsReading.Parameters(thconfig, outputs));
        reading.Result.Status.ShouldBe(StepContract.StatusOk, reading.Log);
        reading.Parsed.GetProperty("complete").GetBoolean().ShouldBeTrue(reading.Log);
        var listed = reading.Paths.ToHashSet(StringComparer.Ordinal);

        var whole = await CompileAsync("whole", entries, thconfig, outputs, own);
        whole.Build.Clean.ShouldBeTrue(whole.Build.Log);
        whole.Build.Files!.ShouldNotBeEmpty();
        whole.Own?.Clean.ShouldBeTrue(whole.Own.Log);

        // Each fixture holds a file nothing reads, so the proof sees the reading leave one out.
        entries.ShouldContain(e => !listed.Contains(e.Name));

        var wrong = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(
            entries.Select((entry, i) => (entry.Name, i)),
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (taken, _) =>
            {
                var without = await CompileAsync($"without-{taken.i}", entries.Where(e => e.Name != taken.Name), thconfig, outputs, own);
                var changed = !without.SameAs(whole);
                var isListed = listed.Contains(taken.Name);
                if (changed && !isListed)
                {
                    wrong.Add($"{taken.Name}: not listed, but the compile changes without it");
                }
                else if (!changed && isListed && listedForNothingHere?.Contains(taken.Name) != true)
                {
                    wrong.Add($"{taken.Name}: listed, but the compile is the same without it");
                }
            });

        wrong.Order(StringComparer.Ordinal).ShouldBeEmpty();
    }

    private static IReadOnlyList<SnapshotEntry> Entries(string fixture) =>
        InputsReading.Entries(Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-inputs", fixture));

    private async Task<Compiled> CompileAsync(string name, IEnumerable<SnapshotEntry> entries, string thconfig, IReadOnlyList<string> outputs, bool own)
    {
        var project = Path.Combine(root, name, "project");
        ProofCompile.Place(project, entries);
        var built = await ProofCompile.BuildAsync(project, thconfig, outputs, CompileTimeout);
        if (!own)
        {
            return new Compiled(built, null);
        }

        // The repository's own exports run after the build, on the same tree; ProofCompile counts only
        // the files a run wrote, so what the build wrote is not counted again.
        var ownBuilt = File.Exists(Path.Combine(project, thconfig))
            ? await ProofCompile.OwnAsync(project, thconfig, CompileTimeout)
            : new ProofOutputs(null, "no configuration");
        return new Compiled(built, ownBuilt);
    }

    /// <summary>One compile of a tree: the pipeline's build and, where asked, the repository's own exports.</summary>
    private sealed record Compiled(ProofOutputs Build, ProofOutputs? Own)
    {
        public bool SameAs(Compiled other) =>
            Build.SameAs(other.Build) && (Own is null ? other.Own is null : other.Own is not null && Own.SameAs(other.Own));
    }
}
