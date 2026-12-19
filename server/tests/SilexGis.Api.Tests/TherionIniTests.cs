// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A project's own <c>therion.ini</c> is read by Therion from the folder it runs in, and can name
/// the programs a compile runs: only the lines that change text, fonts, units and languages are
/// kept, read the way Therion reads the file. The files are invented.
/// </summary>
public sealed class TherionIniTests : IDisposable
{
    private readonly string project = Directory.CreateDirectory(
        Path.Combine(TestScratch.Root, $"silexgis-test-therionini-{Guid.NewGuid():N}", "project")).FullName;

    public void Dispose() => UntrustedFiles.DeleteTree(Path.GetDirectoryName(project)!);

    [Fact]
    public void Every_command_that_names_a_program_a_path_or_anything_but_text_fonts_and_units_goes()
    {
        string[] dropped =
        [
            "mpost-path /nowhere/mpost", "pdftex-path /nowhere/pdftex", "cavern-path /nowhere/cavern",
            "convert-path /nowhere/convert", "identify-path /nowhere/identify", "tmp-remove \"rm -rf x\"",
            "mpost-options \"-ini\"", "source-path /nowhere", "tmp-path /nowhere", "tex-env on",
            "loop-closure survex", "cs-def x \"+proj=longlat\"", "cs-trans a b \"+proj=noop\"",
            "proj-missing-grid download", "tex-refs-registers on", "encoding-sql utf-8", "unknown-command x",
        ];
        foreach (var line in dropped)
        {
            Filter(line + "\n").ShouldBe(("\n", 1), line);
        }
    }

    [Fact]
    public void The_commands_for_text_fonts_units_and_languages_are_kept_byte_for_byte()
    {
        const string Kept =
            "encoding-default utf-8\r\n"
            + "language ro\n"
            + "units metric\n"
            + "text ro \"north\" \"nord\"\n"
            + "tex-fonts raw cmr10 cmti10 cmbx10 cmss10 cmssi10\n"
            + "tex-fonts-optional raw cmr10 cmti10 cmbx10 cmss10 cmssi10\n"
            + "otf2pfb on\n"
            + "pdf-fonts fonts/a.otf b.otf c_1.OTF fonts/sub/d-2.otf e\n"
            + "  # a comment, kept\n"
            + "\n";
        Filter(Kept).ShouldBe((Kept, 0));

        // Bytes outside ASCII in a kept line, in any encoding, come back as they were.
        var latin = new byte[] { (byte)'t', (byte)'e', (byte)'x', (byte)'t', (byte)' ', (byte)'r', (byte)'o', (byte)' ', 0xE2, (byte)' ', 0xFE, (byte)'\n' };
        var (kept, dropped) = TherionIni.Filter(latin);
        kept.ShouldBe(latin);
        dropped.ShouldBe(0);
    }

    [Theory]
    [InlineData("a.otf")]
    [InlineData("fonts/a.otf")]
    [InlineData("fonts/sub-dir/My_Font-2.OTF")]
    [InlineData("a-b")]
    [InlineData(".hidden.otf")]
    [InlineData("...")]
    [InlineData("\"a.otf\"")] // the quotes Therion's reader takes off
    [InlineData("\"fonts/My_Font-2.otf\"")]
    [InlineData("./a.otf")] // the same file
    [InlineData("./fonts/a.otf")]
    [InlineData("\"./fonts/a.otf\"")]
    public void A_font_file_named_by_a_plain_relative_path_keeps_the_line(string name)
    {
        var line = $"pdf-fonts {name} b.otf c.otf d.otf e.otf\n";
        Filter(line).ShouldBe((line, 0));
        TherionIni.IsPlainFontName(name).ShouldBeTrue();
    }

    [Theory]
    [InlineData("-a.otf")] // an option of the converter's
    [InlineData("fonts/-a.otf")]
    [InlineData("../a.otf")] // out of the project
    [InlineData("fonts/../../a.otf")]
    [InlineData("..")]
    [InlineData("./../a.otf")]
    [InlineData("\"../a.otf\"")]
    [InlineData("\"./../a.otf\"")]
    [InlineData("././a.otf")] // one ./ only
    [InlineData("./")]
    [InlineData("\"\"")]
    [InlineData("\"./\"")]
    [InlineData("\"a.otf")] // a quote that does not close
    [InlineData("a.otf\"")]
    [InlineData("\"a\"b.otf\"")] // a quote inside
    [InlineData("\"\"a.otf\"\"")]
    [InlineData("\"-a.otf\"")]
    [InlineData("./-a.otf")]
    [InlineData("\"a;id;.otf\"")]
    [InlineData("\"./a$(id).otf\"")]
    [InlineData("\"/etc/hostname\"")]
    [InlineData("/etc/hostname")] // absolute
    [InlineData("fonts//a.otf")]
    [InlineData("fonts/")]
    [InlineData("a;sh<b;.otf")] // a second command
    [InlineData("a$(id).otf")]
    [InlineData("a${IFS}b.otf")]
    [InlineData("a`id`.otf")]
    [InlineData("'a.otf'")]
    [InlineData("'./a.otf'")]
    [InlineData("a\\b.otf")]
    [InlineData("a|b.otf")]
    [InlineData("a&b.otf")]
    [InlineData("a*.otf")]
    [InlineData("[a.otf]")]
    [InlineData("a\u00e9.otf")] // not ASCII
    public void A_font_file_named_any_other_way_drops_the_whole_line(string name)
    {
        // Therion copies the five font files pdf-fonts names into its working folder and runs its
        // font converter on each through the system's shell, with the file's name on the command line
        // unquoted. One name that is not plain drops the line, wherever it stands in it.
        Filter($"pdf-fonts {name} b.otf c.otf d.otf e.otf\n").ShouldBe(("\n", 1), name);
        Filter($"pdf-fonts a.otf b.otf c.otf d.otf {name}\n").ShouldBe(("\n", 1), name);
        TherionIni.IsPlainFontName(name).ShouldBeFalse(name);
    }

    [Fact]
    public void The_switch_of_the_font_conversion_stays()
    {
        Filter("otf2pfb off\n").ShouldBe(("otf2pfb off\n", 0));
    }

    [TherionFact]
    public async Task A_font_name_built_to_run_a_command_does_so_in_a_real_compile_unless_the_file_is_restricted()
    {
        // The control compiles the project as it came; the other compiles it after Restrict, which every
        // compile is given first. The name runs "touch MARK" in the project's folder, two up from
        // Therion's working folder under the project's own scratch.
        var ct = TestContext.Current.CancellationToken;
        var control = Project("control");
        var restricted = Project("restricted");

        (await CompileAsync(control, ct)).ShouldBeTrue("the control compile did not end");
        File.Exists(Path.Combine(control, "MARK")).ShouldBeTrue("the crafted name ran no command unrestricted: the test proves nothing");

        TherionIni.Restrict(restricted).ShouldBe(1);
        (await CompileAsync(restricted, ct)).ShouldBeTrue("the restricted compile did not end");
        File.Exists(Path.Combine(restricted, "MARK")).ShouldBeFalse();
    }

    private string Project(string name)
    {
        var target = Directory.CreateDirectory(Path.Combine(project, name)).FullName;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-inputs", "basic")))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        Directory.CreateDirectory(Path.Combine(target, "out"));
        Directory.CreateDirectory(Path.Combine(target, ".tmp"));
        const string Crafted = "x;cd${IFS}..;cd${IFS}..;touch${IFS}MARK;.otf";
        foreach (var font in new[] { Crafted, "b.otf", "c.otf", "d.otf", "e.otf" })
        {
            File.WriteAllText(Path.Combine(target, font), "not a font");
        }

        File.WriteAllText(Path.Combine(target, TherionIni.FileName), $"pdf-fonts ./{Crafted} ./b.otf ./c.otf ./d.otf ./e.otf\n");
        return target;
    }

    private static async Task<bool> CompileAsync(string directory, CancellationToken ct)
    {
        var start = new System.Diagnostics.ProcessStartInfo(ExecutableSearch.OnPath("therion")!)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-q");
        start.ArgumentList.Add("spike.thconfig");
        var scratch = Path.Combine(directory, ".tmp");
        start.Environment["HOME"] = scratch;
        start.Environment["TMPDIR"] = scratch;
        start.Environment["TEXMFVAR"] = Path.Combine(scratch, "texmf-var");
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return false;
        }

        await Task.WhenAll(output, error);
        return true;
    }

    [Fact]
    public void A_dropped_command_leaves_an_empty_line_so_the_others_keep_their_numbers()
    {
        Filter("units metric\nmpost-path /x\nlanguage ro\n").ShouldBe(("units metric\n\nlanguage ro\n", 1));
    }

    [Fact]
    public void Lines_are_joined_and_commented_as_Therion_joins_and_comments_them()
    {
        // A command continued over two lines goes whole, and counts once.
        Filter("mpost-path \\\n  /nowhere/mpost\nunits metric\n").ShouldBe(("\n\nunits metric\n", 1));

        // A kept command continued onto a line that looks like a dropped one stays one kept command.
        Filter("text ro \"a\" \\\n mpost-path\n").ShouldBe(("text ro \"a\" \\\n mpost-path\n", 0));

        // Blank before the backslash: Therion's command is what follows on the next line.
        Filter("   \\\nmpost-path /x\n").ShouldBe(("\n\n", 1));

        // A comment continued is all comment.
        Filter("# note \\\nmpost-path /x\n").ShouldBe(("# note \\\nmpost-path /x\n", 0));

        // A command split inside its name is read as Therion reads it.
        Filter("uni\\\nts metric\n").ShouldBe(("uni\\\nts metric\n", 0));
        Filter("mpost-pa\\\nth /x\n").ShouldBe(("\n\n", 1));
    }

    [Fact]
    public void A_command_not_written_plainly_goes()
    {
        Filter("\"units\" metric\n").ShouldBe(("\n", 1));
        Filter("units\"x\" metric\n").ShouldBe(("\n", 1));
        Filter("Units metric\n").ShouldBe(("\n", 1));
        Filter("units\0 metric\nmpost-path /x\n").ShouldBe(("\n\n", 2));
        // A byte-order mark before the first command: Therion reads it as part of the command's name.
        Filter("\u00EF\u00BB\u00BFencoding-default utf-8\n").ShouldBe(("\n", 1));
    }

    [Fact]
    public void The_file_in_the_project_is_rewritten_and_one_with_nothing_to_drop_is_left_as_it_is()
    {
        var ini = Path.Combine(project, TherionIni.FileName);
        File.WriteAllText(ini, "encoding-default utf-8\nmpost-path ./evil.sh\n");
        TherionIni.Restrict(project).ShouldBe(1);
        File.ReadAllText(ini).ShouldBe("encoding-default utf-8\n\n");

        var before = File.GetLastWriteTimeUtc(ini);
        File.SetLastWriteTimeUtc(ini, before.AddDays(-1));
        TherionIni.Restrict(project).ShouldBe(0);
        File.GetLastWriteTimeUtc(ini).ShouldBe(before.AddDays(-1));

        // A therion.ini below the top is not Therion's and not touched.
        var nested = Directory.CreateDirectory(Path.Combine(project, "sub")).FullName;
        File.WriteAllText(Path.Combine(nested, TherionIni.FileName), "mpost-path ./evil.sh\n");
        TherionIni.Restrict(project).ShouldBe(0);
        File.ReadAllText(Path.Combine(nested, TherionIni.FileName)).ShouldBe("mpost-path ./evil.sh\n");
    }

    [Fact]
    public void An_entry_at_the_name_that_is_not_an_ordinary_file_is_removed()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links and pipes are made with the Unix calls.");
        }

        var outside = Path.Combine(Path.GetDirectoryName(project)!, "outside.ini");
        File.WriteAllText(outside, "mpost-path /nowhere/mpost\n");
        File.CreateSymbolicLink(Path.Combine(project, TherionIni.FileName), outside);
        TherionIni.Restrict(project).ShouldBe(1);
        UntrustedFiles.EntryExists(Path.Combine(project, TherionIni.FileName)).ShouldBeFalse();
        File.ReadAllText(outside).ShouldBe("mpost-path /nowhere/mpost\n");

        Directory.CreateDirectory(Path.Combine(project, "Therion.ini"));
        TherionIni.Restrict(project).ShouldBe(1);
        Directory.Exists(Path.Combine(project, "Therion.ini")).ShouldBeFalse();

        var pipe = Path.Combine(project, TherionIni.FileName);
        using (var made = System.Diagnostics.Process.Start("mkfifo", [pipe]))
        {
            made.WaitForExit();
        }

        TherionIni.Restrict(project).ShouldBe(1);
        UntrustedFiles.EntryExists(pipe).ShouldBeFalse();
    }

    private static (string Kept, int Dropped) Filter(string text)
    {
        var (kept, dropped) = TherionIni.Filter(Encoding.Latin1.GetBytes(text));
        return (Encoding.Latin1.GetString(kept), dropped);
    }
}
