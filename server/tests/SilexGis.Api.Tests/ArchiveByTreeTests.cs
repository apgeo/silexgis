// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// A build reads the files of a commit's tree, so two commits that hold the same tree build the
/// same files whatever else differs between them — who made them, when, and with what message.
/// </summary>
/// <remarks>
/// The case that tells a commit's archive from a tree's: a file the repository's attributes mark
/// <c>export-subst</c>, whose <c>$Format:…$</c> placeholders git fills with the commit's own details
/// when it archives a commit, and leaves alone when it archives a tree. Every repository here is
/// made by the test, of invented files.
/// </remarks>
public sealed class ArchiveByTreeTests : IDisposable
{
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-archivetree-{Guid.NewGuid():N}");

    public ArchiveByTreeTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static GitRemote Git() =>
        new(Options.Create(new PipelineOptions { AllowLocalRepositories = true }), NullLogger<GitRemote>.Instance);

    private const string Stamped = "input $Format:%H$\n# made by $Format:%cn$ on $Format:%cd$\n";

    /// <summary>
    /// A repository whose branch <c>main</c> and branch <c>other</c> point at two commits of one tree:
    /// the second commit is empty, by another committer, at another time.
    /// </summary>
    private (TestGitRepository Repository, string First, string Second) TwoCommitsOfOneTree()
    {
        var repository = TestGitRepository.Create(root);
        var first = repository.Commit(
            (".gitattributes", "stamp.th export-subst\n"),
            ("stamp.th", Stamped),
            ("thconfig", "source cave.th\n"),
            ("data/cave.th", "survey a\nendsurvey\n"));
        repository.Git("branch", "other", first);
        repository.GitWith(
            new Dictionary<string, string>
            {
                ["GIT_COMMITTER_NAME"] = "Another Committer",
                ["GIT_COMMITTER_EMAIL"] = "another@t.local",
                ["GIT_COMMITTER_DATE"] = "2003-04-05T06:07:08Z",
            },
            "commit", "--quiet", "--allow-empty", "-m", "another invented change");
        var second = repository.Git("rev-parse", "HEAD").Trim();

        second.ShouldNotBe(first);
        repository.Git("rev-parse", second + "^{tree}").ShouldBe(repository.Git("rev-parse", first + "^{tree}"));
        return (repository, first, second);
    }

    private async Task<(MemoryStream Tar, string Commit)> ArchiveAsync(TestGitRepository repository, string branch)
    {
        var tar = new MemoryStream();
        var commit = await Git().ArchiveAsync(
            new GitSource(repository.Url, branch, null, null), Path.Combine(root, "work-" + Guid.NewGuid().ToString("N")[..8]), tar, CancellationToken.None);
        tar.Position = 0;
        return (tar, commit);
    }

    private async Task<Dictionary<string, byte[]>> FilesOfAsync(MemoryStream tar)
    {
        var destination = Path.Combine(root, "unpacked-" + Guid.NewGuid().ToString("N")[..8]);
        var reading = await RepositorySnapshot.ExtractAsync(tar, destination, 1024 * 1024, 100, CancellationToken.None);
        return reading.Files.ToDictionary(
            name => name, name => File.ReadAllBytes(Path.Combine([destination, .. name.Split('/')])), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Two_commits_of_one_tree_give_the_same_files_path_by_path_an_export_subst_file_included()
    {
        var (repository, first, second) = TwoCommitsOfOneTree();

        var (ofSecond, fetchedSecond) = await ArchiveAsync(repository, "main");
        var (ofFirst, fetchedFirst) = await ArchiveAsync(repository, "other");
        fetchedSecond.ShouldBe(second);
        fetchedFirst.ShouldBe(first);

        var filesOfSecond = await FilesOfAsync(ofSecond);
        var filesOfFirst = await FilesOfAsync(ofFirst);

        filesOfSecond.Keys.Order(StringComparer.Ordinal).ShouldBe([".gitattributes", "data/cave.th", "stamp.th", "thconfig"]);
        filesOfFirst.Keys.Order(StringComparer.Ordinal).ShouldBe(filesOfSecond.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, bytes) in filesOfSecond)
        {
            filesOfFirst[path].ShouldBe(bytes, $"'{path}' differs between two commits of one tree");
        }

        // The placeholders are left as the repository holds them: nothing of either commit is written in.
        System.Text.Encoding.UTF8.GetString(filesOfSecond["stamp.th"]).ShouldBe(Stamped);
    }

    [Fact]
    public async Task A_snapshot_of_a_tree_carries_the_commits_time_on_every_entry_and_no_header_naming_the_commit()
    {
        var (repository, _, second) = TwoCommitsOfOneTree();
        var committed = DateTimeOffset.FromUnixTimeSeconds(long.Parse(repository.Git("log", "-1", "--format=%ct", second).Trim()));
        committed.ShouldBe(new DateTimeOffset(2003, 4, 5, 6, 7, 8, TimeSpan.Zero));

        var (tar, _) = await ArchiveAsync(repository, "main");

        var times = new List<DateTimeOffset>();
        var headers = 0;
        using (var reader = new TarReader(tar, leaveOpen: true))
        {
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes)
                {
                    headers++;
                    continue;
                }

                times.Add(entry.ModificationTime);
            }
        }

        headers.ShouldBe(0);
        times.ShouldNotBeEmpty();
        times.ShouldAllBe(t => t == committed);

        // The reader the fetch step uses takes the commit's time from the entries, with no header to read.
        tar.Position = 0;
        var facts = await RepositorySnapshot.InspectAsync(
            tar, PipelineDefinition.FileName, Path.Combine(root, "definition.yaml"), 1024, CancellationToken.None);
        facts.CommitTime.ShouldBe(committed);
        facts.Files.ShouldBe(4);
    }
}
