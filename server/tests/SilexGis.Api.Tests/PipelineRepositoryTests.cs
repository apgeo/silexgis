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
    public void A_missing_configuration_and_a_pipeline_file_are_refused_with_codes_of_their_own()
    {
        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500))
            .Code.ShouldBe(SurveyPipelineFailures.SourceMissing);

        Write("thconfig", "source cave.th\n");
        Write(PipelineDefinition.FileName, "version: 1\n");
        Should.Throw<SurveyPipelineException>(() => RepositoryScaffold.Write(root, "thconfig", ["lox"], 500))
            .Code.ShouldBe(SurveyPipelineFailures.PipelineFileUnsupported);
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
