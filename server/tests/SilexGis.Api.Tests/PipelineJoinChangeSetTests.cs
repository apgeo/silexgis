// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Pipelines.Joins;

namespace SilexGis.Api.Tests;

/// <summary>The changed files as they are kept and handed over: the same bytes each time, and a patch git itself takes.</summary>
public sealed class PipelineJoinChangeSetTests : IDisposable
{
    private readonly string root = JoinSurveys.Folder();

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>One of every kind of file a project has; the encodings and line ends git is known to be careless with.</summary>
    private static List<JoinChangedFile> Files()
    {
        var latin2 = Encoding.GetEncoding("iso-8859-2");
        byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
        return
        [
            new("caves/crlf.th", Bytes("survey a\r\n  input b.th\r\nendsurvey\r\n"), Bytes("survey a\r\n  input b.th\r\n  input c.th\r\nendsurvey\r\n")),
            new("caves/latin2.th", latin2.GetBytes("# peşteră\nsurvey a\nendsurvey"), latin2.GetBytes("# peşteră\nsurvey a\n  input c.th\nendsurvey")),
            new("caves/lf.th", Bytes("survey a\nendsurvey\n"), Bytes("survey a\n  input c.th\nendsurvey\n")),
            new("caves/marked.th", [.. Encoding.UTF8.Preamble, .. Bytes("survey a\nendsurvey\n")], [.. Encoding.UTF8.Preamble, .. Bytes("survey a\n\nendsurvey\n")]),
            new("caves/peșteră nouă/branch.th", null, Bytes("survey branch\nendsurvey")),
            new("caves/photo.bin", null, [0, 1, 2, 255, 254, 0, 10, 13, 10]),
        ];
    }

    static PipelineJoinChangeSetTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private async Task<string> SetAsync(string name)
    {
        var work = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        var patch = Path.Combine(root, name + ".patch");
        await JoinPatch.WriteAsync(Files(), work, patch, CancellationToken.None);
        var set = Path.Combine(root, name + ".tar");
        await JoinChangeSet.WriteAsync(set, JoinSurveys.Commit, Files(), patch, CancellationToken.None);
        return set;
    }

    [Fact]
    public async Task The_patch_applied_to_the_commits_files_gives_the_changed_files_byte_for_byte()
    {
        await SetAsync("made");
        var repository = Directory.CreateDirectory(Path.Combine(root, "repository")).FullName;
        Git(repository, "init", "-q");
        Git(repository, "config", "core.autocrlf", "false");
        foreach (var file in Files().Where(f => f.Before is not null))
        {
            var path = Path.Combine(repository, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, file.Before!);
        }

        Git(repository, "apply", Path.Combine(root, "made.patch"));

        foreach (var file in Files())
        {
            (await File.ReadAllBytesAsync(Path.Combine(repository, file.Path))).ShouldBe(file.After, file.Path);
        }

        var text = await File.ReadAllTextAsync(Path.Combine(root, "made.patch"));
        text.ShouldNotContain(root);
        text.ShouldNotContain("From:");
    }

    private static void Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardError = true };
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        using var git = Process.Start(start)!;
        var said = git.StandardError.ReadToEnd();
        git.WaitForExit();
        git.ExitCode.ShouldBe(0, said);
    }

    [Fact]
    public async Task The_same_files_on_the_same_commit_make_the_same_set_and_a_changed_one_is_not_opened()
    {
        var first = await SetAsync("first");
        await Task.Delay(1100);
        var second = await SetAsync("second");

        var bytes = await File.ReadAllBytesAsync(first);
        bytes.ShouldBe(await File.ReadAllBytesAsync(second));

        var hash = JoinChangeSet.Hash(bytes);
        await using (var opened = await JoinChangeSet.OpenAsync(first, hash, CancellationToken.None))
        {
            opened.ShouldNotBeNull();
            var read = new List<(string Path, byte[] Content)>();
            var set = await JoinChangeSet.ReadAsync(
                opened,
                patch: null,
                async (file, content) =>
                {
                    using var memory = new MemoryStream();
                    await content.CopyToAsync(memory);
                    read.Add((file.Path, memory.ToArray()));
                },
                CancellationToken.None);
            set.Base.ShouldBe(JoinSurveys.Commit);
            read.Select(r => r.Path).ShouldBe(Files().Select(f => f.Path));
            read.Zip(Files()).ShouldAllBe(p => p.First.Content.SequenceEqual(p.Second.After));
            set.Files.Select(f => f.New).ShouldBe([false, false, false, false, true, true]);
        }

        bytes[^2000] ^= 1;
        await File.WriteAllBytesAsync(first, bytes);
        (await JoinChangeSet.OpenAsync(first, hash, CancellationToken.None)).ShouldBeNull();
        (await JoinChangeSet.OpenAsync(first, null, CancellationToken.None)).ShouldBeNull();
        (await JoinChangeSet.OpenAsync(first + "x", hash, CancellationToken.None)).ShouldBeNull();
    }

    [Theory]
    [InlineData(PipelineStatus.Succeeded, true, "which ended well.", "terminat cu bine.")]
    [InlineData(PipelineStatus.Succeeded, null, "which ended well.", "terminat cu bine.")]
    [InlineData(PipelineStatus.Succeeded, false, "does NOT hold the new survey", "NU cuprinde topografia nouă")]
    [InlineData(PipelineStatus.Failed, null, "which FAILED", "A EȘUAT")]
    [InlineData(null, null, "Not tried with a build.", "Neîncercate cu o construire.")]
    public void The_note_says_how_the_trial_ended_and_whether_it_held_the_new_survey(PipelineStatus? trial, bool? selected, string english, string romanian)
    {
        string Note(bool ro) => PipelineJoinDownloads.Text(new JoinNote(ro, "Invented", "main", JoinSurveys.Commit, trial, selected, Position: false), []);

        Note(false).ShouldContain(english);
        Note(true).ShouldContain(romanian);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_zip_holds_the_files_the_patch_and_a_note_in_the_readers_language(bool romanian)
    {
        var set = await SetAsync("zipped");
        using var zipped = new MemoryStream();
        await using (var stream = File.OpenRead(set))
        {
            await PipelineJoinDownloads.WriteZipAsync(
                stream, zipped, new JoinNote(romanian, "Invented", "main", JoinSurveys.Commit, PipelineStatus.Failed, Selected: null, Position: true), CancellationToken.None);
        }

        zipped.Position = 0;
        using var zip = new ZipArchive(zipped);
        zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ShouldBe(
            Files().Select(f => "changed-files/" + f.Path).Concat(["join.patch", "README.txt"]).Order(StringComparer.Ordinal));
        using (var file = new MemoryStream())
        {
            await using var entry = await zip.GetEntry("changed-files/caves/latin2.th")!.OpenAsync();
            await entry.CopyToAsync(file);
            file.ToArray().ShouldBe(Files()[1].After);
        }

        using var reader = new StreamReader(await zip.GetEntry("README.txt")!.OpenAsync());
        var note = await reader.ReadToEndAsync();
        note.ShouldContain("git apply join.patch");
        note.ShouldContain(JoinSurveys.Commit);
        note.ShouldContain(romanian ? "poziția" : "position");
    }
}
