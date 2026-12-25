// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Text.RegularExpressions;
using Shouldly;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// Every setting of the build worker's program is named, written out in full, where whoever sets a
/// worker up reads. The guard over the application's settings does not see them: they are bound in
/// a program the application does not reference.
/// </summary>
public sealed class WorkerOptionsDocumentationTests
{
    /// <summary>
    /// What is read by a person who sets a worker up: the guide, and the file that starts one, which
    /// is a document of its settings too.
    /// </summary>
    public static TheoryData<string> Documents() =>
        [Path.Combine("docs", "INSTALL.md"), Path.Combine("deploy", "docker-compose.worker.yml")];

    [Theory]
    [MemberData(nameof(Documents))]
    public void Every_setting_of_the_worker_is_named_in_the_document(string document)
    {
        var text = File.ReadAllText(Path.Combine(WorkingTree(), document));

        Settings().Where(s => !Regex.IsMatch(text, Regex.Escape(s) + "(?![A-Za-z0-9_])")).ShouldBeEmpty(document);
    }

    [Fact]
    public void The_settings_found_are_the_ones_the_program_binds()
    {
        Settings().ShouldBe(
            [
                "SILEXGIS__Worker__AliveFile",
                "SILEXGIS__Worker__AllowInsecureServer",
                "SILEXGIS__Worker__Capabilities",
                "SILEXGIS__Worker__Server",
                "SILEXGIS__Worker__Token",
                "SILEXGIS__Worker__TokenFile",
                "SILEXGIS__Worker__WorkDir",
            ]);
    }

    private static IReadOnlyList<string> Settings() =>
        [.. typeof(WorkerOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true })
            .Select(p => WorkerOptions.Variable(p.Name))
            .Order(StringComparer.Ordinal)];

    private static string WorkingTree()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "deploy", ".env.example")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The working tree was not found above the test's output.");
    }
}
