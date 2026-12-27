// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The parts of a repository build that need no database: reading the branch with git, unpacking
/// the snapshot it gives, and writing the build's configuration around the repository's own.
/// </summary>
/// <remarks>Every repository and archive here is made by the test, of invented files.</remarks>
public sealed class PipelineRepositoryTests : IDisposable
{
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-piperepo-{Guid.NewGuid():N}");

    public PipelineRepositoryTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static GitRemote Git(bool allowLocal = true, long maxBytes = 256L * 1024 * 1024) =>
        new(Options.Create(new PipelineOptions { AllowLocalRepositories = allowLocal, MaxRepositoryBytes = maxBytes }), NullLogger<GitRemote>.Instance);

    [Theory]
    [InlineData("https://git.example.invalid/club/cave.git", false, true)]
    [InlineData("https://git.example.invalid:8443/cave", false, true)]
    [InlineData("http://git.example.invalid/cave.git", false, false)]
    [InlineData("ssh://git@git.example.invalid/cave.git", false, false)]
    [InlineData("git@git.example.invalid:cave.git", false, false)]
    [InlineData("https://name:secret@git.example.invalid/cave.git", false, false)]
    [InlineData("https://git.example.invalid/ cave.git", false, false)]
    [InlineData("ext::sh -c touch% /tmp/x", false, false)]
    [InlineData("file:///srv/git/cave.git", false, false)]
    [InlineData("file:///srv/git/cave.git", true, true)]
    [InlineData("file://server/share/cave.git", true, false)]
    [InlineData("/srv/git/cave.git", true, false)]
    [InlineData("", false, false)]
    public void Only_an_https_address_without_credentials_or_where_allowed_a_local_one_is_accepted(string url, bool allowLocal, bool accepted) =>
        GitRemote.AllowedUrl(url, allowLocal).ShouldBe(accepted);

    [Theory]
    [InlineData("main", true)]
    [InlineData("survey/2026-summer", true)]
    [InlineData("v1.2+fix", true)]
    [InlineData("-upload-pack=touch", false)]
    [InlineData(".hidden", false)]
    [InlineData("a..b", false)]
    [InlineData("a//b", false)]
    [InlineData("trailing/", false)]
    [InlineData("name.lock", false)]
    [InlineData("at@{1}", false)]
    [InlineData("with space", false)]
    [InlineData("", false)]
    public void A_branch_name_git_could_read_as_an_option_or_a_revision_is_refused(string branch, bool accepted) =>
        GitRemote.AllowedBranch(branch).ShouldBe(accepted);

    [Fact]
    public async Task The_head_of_a_branch_is_read_and_archived_as_the_commits_files()
    {
        var repository = TestGitRepository.Create(root);
        repository.Commit(("thconfig", "source cave.th\n"), ("cave.th", "survey a\nendsurvey\n"));
        var head = repository.Commit(("data/notes.txt", "invented\n"));
        var source = new GitSource(repository.Url, "main", null, null);
        var work = Path.Combine(root, "work");

        (await Git().HeadAsync(source, work, CancellationToken.None)).ShouldBe(head);

        await using var tar = new MemoryStream();
        (await Git().ArchiveAsync(source, work, tar, CancellationToken.None)).ShouldBe(head);
        tar.Position = 0;
        var reading = await RepositorySnapshot.ExtractAsync(tar, Path.Combine(root, "unpacked"), 1024 * 1024, 100, CancellationToken.None);
        reading.Files.Order(StringComparer.Ordinal).ShouldBe(["cave.th", "data/notes.txt", "thconfig"]);
        reading.LinksSkipped.ShouldBe(0);

        // Nothing of the fetch is left behind in the work folder.
        Directory.EnumerateFileSystemEntries(work).ShouldBeEmpty();
    }

    [Fact]
    public async Task Every_entry_of_a_snapshot_carries_the_commits_committer_time_and_no_header_names_the_commit()
    {
        // A build reads the commit's time off the snapshot's entries rather than asking git again:
        // the fetch archives the commit's tree and stamps every entry, directories included, with
        // the committer's time — not the author's, which is set apart here to tell the two apart.
        // An archive of a tree carries no global header naming a commit.
        var repository = TestGitRepository.Create(root);
        System.IO.File.WriteAllText(Path.Combine(repository.Path, "thconfig"), "source cave.th\n");
        Directory.CreateDirectory(Path.Combine(repository.Path, "data"));
        System.IO.File.WriteAllText(Path.Combine(repository.Path, "data", "cave.th"), "survey a\nendsurvey\n");
        repository.Git("add", "--all");
        repository.Git("commit", "--quiet", "--date", "2001-02-03T04:05:06Z", "-m", "invented change");
        var head = repository.Git("rev-parse", "HEAD").Trim();
        var committed = DateTimeOffset.FromUnixTimeSeconds(long.Parse(repository.Git("log", "-1", "--format=%ct").Trim()));
        var authored = DateTimeOffset.FromUnixTimeSeconds(long.Parse(repository.Git("log", "-1", "--format=%at").Trim()));
        authored.ShouldNotBe(committed);

        await using var tar = new MemoryStream();
        (await Git().ArchiveAsync(new GitSource(repository.Url, "main", null, null), Path.Combine(root, "work"), tar, CancellationToken.None))
            .ShouldBe(head);
        tar.Position = 0;

        var times = new List<DateTimeOffset>();
        string? named = null;
        using (var reader = new TarReader(tar))
        {
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry is PaxGlobalExtendedAttributesTarEntry global)
                {
                    named = global.GlobalExtendedAttributes.GetValueOrDefault("comment");
                    continue;
                }

                times.Add(entry.ModificationTime);
            }
        }

        named.ShouldBeNull();
        times.Count.ShouldBe(3);
        times.ShouldAllBe(t => t == committed);
    }

    [Fact]
    public async Task A_branch_the_repository_does_not_have_and_a_repository_that_is_not_there_are_told_apart()
    {
        var repository = TestGitRepository.Create(root);
        repository.Commit(("thconfig", "source cave.th\n"));
        var work = Path.Combine(root, "work");

        var missingBranch = await Should.ThrowAsync<PipelineGitException>(
            Git().HeadAsync(new GitSource(repository.Url, "other", null, null), work, CancellationToken.None));
        missingBranch.Code.ShouldBe(GitRemote.BranchMissingCode);

        var nowhere = new Uri(Path.Combine(root, "nowhere") + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
        var missingRepository = await Should.ThrowAsync<PipelineGitException>(
            Git().HeadAsync(new GitSource(nowhere, "main", null, null), work, CancellationToken.None));
        missingRepository.Code.ShouldNotBe(GitRemote.BranchMissingCode);
        missingRepository.Code.ShouldStartWith("pipeline.");
    }

    [Fact]
    public async Task A_local_repository_is_refused_by_git_itself_where_local_repositories_are_not_allowed()
    {
        var repository = TestGitRepository.Create(root);
        repository.Commit(("thconfig", "source cave.th\n"));

        // The route refuses the address before git sees it; this is the second wall, in case a
        // stored address outlives the setting that allowed it.
        await Should.ThrowAsync<PipelineGitException>(
            Git(allowLocal: false).HeadAsync(new GitSource(repository.Url, "main", null, null), Path.Combine(root, "work"), CancellationToken.None));
    }

    [Fact]
    public async Task A_repository_larger_than_the_bound_is_refused_before_it_is_archived()
    {
        var repository = TestGitRepository.Create(root);
        var noise = new byte[256 * 1024];
        new Random(7).NextBytes(noise);
        repository.Commit(("thconfig", "source cave.th\n"), ("big.bin", Convert.ToBase64String(noise)));

        await using var tar = new MemoryStream();
        var refused = await Should.ThrowAsync<PipelineGitException>(Git(maxBytes: 64 * 1024).ArchiveAsync(
            new GitSource(repository.Url, "main", null, null), Path.Combine(root, "work"), tar, CancellationToken.None));
        refused.Code.ShouldBe(GitRemote.TooLargeCode);
    }

    [Fact]
    public async Task Links_in_a_snapshot_are_skipped_and_counted_and_pax_headers_are_read_past()
    {
        await using var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            await writer.WriteEntryAsync(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = new string('0', 40) }));
            await writer.WriteEntryAsync(File("thconfig", "source cave.th\n"));
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, "cave/"));
            await writer.WriteEntryAsync(File("cave/cave.th", "survey a\nendsurvey\n"));
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "outside") { LinkName = "/etc/passwd" });
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.HardLink, "again") { LinkName = "thconfig" });
        }

        tar.Position = 0;
        var destination = Path.Combine(root, "unpacked");
        var reading = await RepositorySnapshot.ExtractAsync(tar, destination, 1024 * 1024, 100, CancellationToken.None);

        reading.Files.Order(StringComparer.Ordinal).ShouldBe(["cave/cave.th", "thconfig"]);
        reading.LinksSkipped.ShouldBe(2);
        System.IO.File.Exists(Path.Combine(destination, "outside")).ShouldBeFalse();
        System.IO.File.Exists(Path.Combine(destination, "again")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("../escape.th")]
    [InlineData("/etc/escape.th")]
    public async Task A_snapshot_entry_that_would_land_outside_the_project_is_refused(string name)
    {
        await using var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            await writer.WriteEntryAsync(File(name, "invented"));
        }

        tar.Position = 0;
        var refused = await Should.ThrowAsync<SurveyPipelineException>(
            RepositorySnapshot.ExtractAsync(tar, Path.Combine(root, "unpacked"), 1024 * 1024, 100, CancellationToken.None));
        refused.Code.ShouldBe(SurveyPipelineFailures.ArchiveInvalid);
    }

    [Fact]
    public async Task A_snapshot_past_its_bounds_is_refused_as_too_large()
    {
        await using var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            for (var i = 0; i < 5; i++)
            {
                await writer.WriteEntryAsync(File($"f{i}.th", new string('x', 100)));
            }
        }

        tar.Position = 0;
        (await Should.ThrowAsync<SurveyPipelineException>(
            RepositorySnapshot.ExtractAsync(tar, Path.Combine(root, "few"), 1024 * 1024, 3, CancellationToken.None)))
            .Code.ShouldBe(SurveyPipelineFailures.ArchiveTooLarge);
        tar.Position = 0;
        (await Should.ThrowAsync<SurveyPipelineException>(
            RepositorySnapshot.ExtractAsync(tar, Path.Combine(root, "small"), 250, 100, CancellationToken.None)))
            .Code.ShouldBe(SurveyPipelineFailures.ArchiveTooLarge);

        // Each bound is checked before the entry past it is written, not after.
        System.IO.File.Exists(Path.Combine(root, "few", "f3.th")).ShouldBeFalse();
        System.IO.File.Exists(Path.Combine(root, "small", "f1.th")).ShouldBeTrue();
        System.IO.File.Exists(Path.Combine(root, "small", "f2.th")).ShouldBeFalse();
    }

    [Fact]
    public void The_build_configuration_inputs_a_copy_of_the_repositorys_beside_it_with_its_exports_silenced()
    {
        Write("survey/thconfig", "source cave.th\nexport map -o ../out/cave.pdf \\\n  -layout local\nexport model -o cave.lox\n");
        Write("survey/cave.th", "survey a\nendsurvey\n");

        var scaffold = RepositoryScaffold.Write(root, "survey/thconfig", ["plan-pdf", "lox"], 500);

        scaffold.ConfigFileName.ShouldBe(RepositoryScaffold.ConfigFileName);
        var config = Read(RepositoryScaffold.ConfigFileName);
        config.ShouldContain("input \"survey/silexgis-source.thconfig\"");
        config.ShouldNotContain("source silexgis.th");
        var copy = Read("survey/" + RepositoryScaffold.CopyFileName);
        copy.ShouldBe("source cave.th\n# export map -o ../out/cave.pdf \\\n#   -layout local\n# export model -o cave.lox\n");
        scaffold.GeneratedFiles.ShouldBe([RepositoryScaffold.ConfigFileName, "survey/" + RepositoryScaffold.CopyFileName]);
        scaffold.ExpectedOutputs.ShouldAllBe(o => o.RelativePath.StartsWith(RepositoryScaffold.OutputDirectory + "/", StringComparison.Ordinal));
        Directory.Exists(Path.Combine(root, RepositoryScaffold.OutputDirectory)).ShouldBeTrue();

        // The original is left as it was.
        Read("survey/thconfig").ShouldStartWith("source cave.th\nexport map");
    }

    [Fact]
    public void The_builds_exports_are_given_before_the_repositorys_configuration_the_model_first()
    {
        Write("thconfig", "source cave.th\nexport map -o plan.pdf\n");

        RepositoryScaffold.Write(root, "thconfig", ["plan-pdf", "kml", "lox"], 500, scaleGiven: true, ownExports: true, out _);

        var lines = Read(RepositoryScaffold.ConfigFileName).Split('\n').Where(l => l.StartsWith("export ", StringComparison.Ordinal) || l.StartsWith("input ", StringComparison.Ordinal)).ToList();
        lines.Count.ShouldBe(4);
        lines[0].ShouldStartWith("export model");
        lines[2].ShouldStartWith("export map");
        lines[^1].ShouldBe($"input \"{RepositoryScaffold.CopyFileName}\"");
    }

    [Fact]
    public void The_language_the_repositorys_configuration_sets_is_said_before_the_builds_layout_and_exports()
    {
        Write("thconfig", "source cave.th\nexport map -o plan.pdf\nlanguage ro\n");

        RepositoryScaffold.Write(root, "thconfig", ["plan-pdf", "lox"], 500);

        var lines = Read(RepositoryScaffold.ConfigFileName).Split('\n').ToList();
        var said = lines.IndexOf("language ro");
        said.ShouldBeGreaterThan(0);
        said.ShouldBeLessThan(lines.FindIndex(l => l.StartsWith("layout ", StringComparison.Ordinal)));
        said.ShouldBeLessThan(lines.FindIndex(l => l.StartsWith("export ", StringComparison.Ordinal)));

        Write("thconfig", "source cave.th\nexport map -o plan.pdf\n");
        RepositoryScaffold.Write(root, "thconfig", ["plan-pdf", "lox"], 500);
        Read(RepositoryScaffold.ConfigFileName).ShouldNotContain("language");
    }

    [Fact]
    public void The_folders_the_projects_own_exports_write_into_are_made_inside_the_project()
    {
        Write("cave/thconfig", "source cave.th\ninput ../shared/more.thconfig\nexport map -o \"drawn maps/a4/plan.pdf\"\nexport model -output ../models/cave.lox\n# export map -o silent/plan.pdf\n");
        Write("shared/more.thconfig", "export database -fmt sql -o tables/cave.sql\n");

        RepositoryScaffold.Write(root, "cave/thconfig", ["lox"], 500, scaleGiven: true, ownExports: true, out _);

        Folders().ShouldBe(["cave", "cave/drawn maps", "cave/drawn maps/a4", "models", "shared", "shared/tables", RepositoryScaffold.OutputDirectory]);
    }

    [Fact]
    public void Exports_turned_into_comments_get_no_folder_and_those_of_a_file_the_configuration_inputs_do()
    {
        Write("thconfig", "input more.thconfig\nexport map -o maps/plan.pdf\n");
        Write("more.thconfig", "export database -fmt sql -o tables/cave.sql\n");

        RepositoryScaffold.Write(root, "thconfig", ["lox"], 500);

        Folders().ShouldBe([RepositoryScaffold.OutputDirectory, "tables"]);
    }

    [Fact]
    public void No_folder_is_made_for_an_export_that_leaves_the_project_or_would_take_a_name_of_the_compiles()
    {
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        System.IO.File.WriteAllText(
            Path.Combine(project, "thconfig"),
            $"export map -o ../climbed/plan.pdf\nexport map -o sub/../../climbed/plan.pdf\nexport map -o {outside}/rooted/plan.pdf\n"
            + "export map -o linked/within/plan.pdf\nexport map -o notes.txt/within/plan.pdf\nexport map -o .tmp/within/plan.pdf\nexport map -o therion.log/plan.pdf\n");
        System.IO.File.WriteAllText(Path.Combine(project, "notes.txt"), "invented");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(project, "linked"), outside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links were not exercised: this host refuses to create a symbolic link. ({e.GetType().Name})");
        }

        RepositoryScaffold.Write(project, "thconfig", ["lox"], 500, scaleGiven: true, ownExports: true, out _);

        Directory.EnumerateFileSystemEntries(outside).ShouldBeEmpty();
        Directory.EnumerateDirectories(root).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["outside", "project"]);
        Directory.EnumerateDirectories(project).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["linked", RepositoryScaffold.OutputDirectory]);
    }

    [Fact]
    public void The_builds_own_database_export_is_asked_for_in_utf8_so_that_names_keep_their_letters()
    {
        Write("thconfig", "source cave.th\n");
        Write("cave.th", "survey a\nendsurvey\n");

        RepositoryScaffold.Write(root, "thconfig", ["sql"], 500);

        Read(RepositoryScaffold.ConfigFileName).Split('\n')
            .Single(line => line.StartsWith("export database", StringComparison.Ordinal))
            .ShouldContain(" -enc utf-8 ");
    }

    [Fact]
    public void Without_a_scale_of_its_own_the_build_draws_at_the_scale_of_the_projects_own_layout()
    {
        Write("thconfig", "source cave.th\nlayout big\n  scale 1 5000\nendlayout\nexport map -o plan.pdf -layout big\n");
        Write("cave.th", "survey a\nendsurvey\n");

        RepositoryScaffold.Write(root, "thconfig", ["plan-pdf"], 500, scaleGiven: false, out var drawnAt);
        drawnAt.ShouldBe(5000);
        Read(RepositoryScaffold.ConfigFileName).ShouldContain("scale 1 5000");

        // A scale the build gives is drawn at whatever the project's layout says.
        RepositoryScaffold.Write(root, "thconfig", ["plan-pdf"], 250, scaleGiven: true, out drawnAt);
        drawnAt.ShouldBe(250);
        Read(RepositoryScaffold.ConfigFileName).ShouldContain("scale 1 250");
        Read(RepositoryScaffold.ConfigFileName).ShouldNotContain("scale 1 5000");

        // A project with no layout scale is drawn at the installation's.
        Write("thconfig", "source cave.th\nexport map -o plan.pdf\n");
        RepositoryScaffold.Write(root, "thconfig", ["plan-pdf"], 500, scaleGiven: false, out drawnAt);
        drawnAt.ShouldBe(500);
        Read(RepositoryScaffold.ConfigFileName).ShouldContain("scale 1 500");
    }

    private List<string> Folders() =>
        [.. Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
            .Select(d => Path.GetRelativePath(root, d).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void A_configuration_in_latin_1_is_copied_byte_for_byte_but_for_its_exports()
    {
        // An invented project whose configuration is not UTF-8: a Latin-1 'é' in a comment and in a
        // path, and Windows line endings.
        var latin1 = System.Text.Encoding.Latin1;
        var original = latin1.GetBytes("encoding iso8859-1\r\n# grotte invent\u00e9e\r\nsource \"cave/grotte_\u00e9.th\"\r\nexport model -o cave.lox\r\n");
        System.IO.File.WriteAllBytes(Path.Combine(root, "thconfig"), original);

        RepositoryScaffold.Write(root, "thconfig", ["lox"], 500);

        var copy = System.IO.File.ReadAllBytes(Path.Combine(root, RepositoryScaffold.CopyFileName));
        copy.ShouldBe(latin1.GetBytes("encoding iso8859-1\r\n# grotte invent\u00e9e\r\nsource \"cave/grotte_\u00e9.th\"\r\n# export model -o cave.lox\r\n"));

        // Every byte outside the line turned into a comment is the original's.
        var at = copy.AsSpan().IndexOf(latin1.GetBytes("# export model"));
        copy[..at].ShouldBe(original[..at]);
        copy[(at + 2)..].ShouldBe(original[at..]);
    }

    [Fact]
    public void A_system_command_is_refused_in_the_configuration_and_in_any_file_it_inputs_naming_the_file_and_line()
    {
        Write("thconfig", "source cave.th\ninput parts/more.thconfig\n");
        Write("parts/more.thconfig", "# invented\ninput ../deeper.thconfig\n");
        Write("deeper.thconfig", "encoding utf-8\n\n  SYSTEM \"touch /tmp/x\"\n");

        var refused = Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500));
        refused.Code.ShouldBe(SurveyPipelineFailures.ConfigRefused);
        refused.Message.ShouldStartWith("deeper.thconfig, line 3:");
        System.IO.File.Exists(Path.Combine(root, RepositoryScaffold.ConfigFileName)).ShouldBeFalse();
    }

    [Fact]
    public void A_system_word_inside_a_layout_is_refused_too()
    {
        Write("thconfig", "source cave.th\nlayout l\n  code tex-map\n    system is just a word here\n  endcode\nendlayout\n");

        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500))
            .Message.ShouldStartWith("thconfig, line 4:");
    }

    [Theory]
    [InlineData("input ../project/elsewhere.thconfig\n")]
    [InlineData("input /etc/elsewhere.thconfig\n")]
    [InlineData("input not-there.thconfig\n")]
    [InlineData("layout l\n  input not-there.thconfig\nendlayout\n")]
    public void An_input_that_cannot_be_followed_inside_the_repository_is_refused(string inputs)
    {
        Write("thconfig", "source cave.th\n" + inputs);
        Write("cave.th", "survey a\nendsurvey\n");

        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500))
            .Code.ShouldBe(SurveyPipelineFailures.ConfigRefused);
    }

    [Fact]
    public void An_input_found_from_the_repositorys_root_is_followed_and_checked()
    {
        Write("survey/thconfig", "source cave.th\ninput common/settings.thc\n");
        Write("survey/cave.th", "survey a\nendsurvey\n");
        Write("common/settings.thc", "system \"echo\"\n");

        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "survey/thconfig", ["lox"], 500))
            .Message.ShouldStartWith("common/settings.thc, line 1:");
    }

    [Fact]
    public void Inputs_that_name_each_other_are_read_once_each()
    {
        // Ten inputs of itself, nested eight deep, would be a hundred million reads without a
        // record of what was read.
        Write("thconfig", "source cave.th\n" + string.Concat(Enumerable.Repeat("input thconfig\ninput other.thc\n", 10)));
        Write("other.thc", "input thconfig\ninput other.thc\n");
        Write("cave.th", "survey a\nendsurvey\n");

        Should.NotThrow(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500));
    }

    [Fact]
    public void Inputs_nested_deeper_than_a_build_follows_are_refused_rather_than_left_unread()
    {
        Write("thconfig", "source cave.th\ninput c1.thc\n");
        for (var i = 1; i <= 9; i++)
        {
            Write($"c{i}.thc", i < 9 ? $"input c{i + 1}.thc\n" : "system \"echo\"\n");
        }

        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500))
            .Code.ShouldBe(SurveyPipelineFailures.ConfigRefused);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.20.30.40", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("100.100.100.100", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("93.184.216.34", false)]
    [InlineData("2606:4700::1111", false)]
    public void Addresses_of_the_servers_own_networks_are_told_from_the_internets(string address, bool inside) =>
        GitRemote.Internal(System.Net.IPAddress.Parse(address)).ShouldBe(inside);

    [Theory]
    [InlineData("https://127.0.0.1/club/cave.git")]
    [InlineData("https://[::1]/club/cave.git")]
    [InlineData("https://localhost/club/cave.git")]
    [InlineData("https://169.254.169.254/latest")]
    public async Task A_repository_on_the_servers_own_network_is_refused_before_git_is_asked(string url)
    {
        var refused = await Should.ThrowAsync<PipelineGitException>(
            Git().HeadAsync(new GitSource(url, "main", null, null), Path.Combine(root, "work"), CancellationToken.None));
        refused.Code.ShouldBe(GitRemote.PrivateAddressCode);
    }

    [Fact]
    public void A_missing_configuration_is_refused_and_a_pipeline_file_beside_it_is_left_to_the_planner()
    {
        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500))
            .Code.ShouldBe(SurveyPipelineFailures.SourceMissing);

        Write("thconfig", "source cave.th\n");
        Write(PipelineDefinition.FileName, "version: 1\n");
        RepositoryScaffold.Write(root, "thconfig", ["lox"], 500).ExpectedOutputs
            .ShouldBe(RepositoryScaffold.ExpectedOutputs(["lox"], 500));
    }

    [Fact]
    public async Task A_snapshots_headers_give_its_counts_its_commit_time_and_its_pipeline_file()
    {
        var at = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        await using var tar = await TarOfAsync(
            (File("thconfig", "source cave.th\n"), at),
            (File(PipelineDefinition.FileName, "version: 1\n"), at),
            (new PaxTarEntry(TarEntryType.SymbolicLink, "outside") { LinkName = "/etc/passwd" }, at));
        var copy = Path.Combine(root, "definition.yaml");

        var facts = await RepositorySnapshot.InspectAsync(tar, PipelineDefinition.FileName, copy, 1024, CancellationToken.None);

        facts.Files.ShouldBe(2);
        facts.Links.ShouldBe(1);
        facts.CommitTime.ShouldBe(at);
        facts.RootFile.ShouldBe(SnapshotRootFile.Written);
        System.IO.File.ReadAllText(copy).ShouldBe("version: 1\n");
    }

    [Fact]
    public async Task A_pipeline_file_that_is_a_link_a_folder_or_too_large_is_told_apart_and_not_copied()
    {
        var at = DateTimeOffset.UnixEpoch;
        await using var link = await TarOfAsync((new PaxTarEntry(TarEntryType.SymbolicLink, PipelineDefinition.FileName) { LinkName = "/etc/passwd" }, at));
        await using var folder = await TarOfAsync((File(PipelineDefinition.FileName + "/inside", "x"), at));
        await using var large = await TarOfAsync((File(PipelineDefinition.FileName, new string('x', 2048)), at));
        await using var none = await TarOfAsync((File("thconfig", "x"), at));

        foreach (var (tar, expected) in new[]
                 {
                     (link, SnapshotRootFile.NotRegular), (folder, SnapshotRootFile.NotRegular),
                     (large, SnapshotRootFile.TooLarge), (none, SnapshotRootFile.Absent),
                 })
        {
            var copy = Path.Combine(root, $"definition-{Guid.NewGuid():N}.yaml");
            (await RepositorySnapshot.InspectAsync(tar, PipelineDefinition.FileName, copy, 1024, CancellationToken.None)).RootFile.ShouldBe(expected);
            System.IO.File.Exists(copy).ShouldBeFalse();
        }
    }

    private static async Task<MemoryStream> TarOfAsync(params (TarEntry Entry, DateTimeOffset At)[] entries)
    {
        var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (entry, at) in entries)
            {
                entry.ModificationTime = at;
                await writer.WriteEntryAsync(entry);
            }
        }

        tar.Position = 0;
        return tar;
    }

    private static PaxTarEntry File(string name, string text) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) };

    private void Write(string relative, string text)
    {
        var path = Path.Combine([root, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
    }

    private string Read(string relative) => System.IO.File.ReadAllText(Path.Combine([root, .. relative.Split('/')]));
}
