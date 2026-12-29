// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The stand-in git server is only worth what its likeness to the real one shows: one script of
/// calls about repositories, collaborators and branch rules is run against both, and what each call
/// answered — or how it was refused — is compared, step by step.
/// </summary>
/// <remarks>Every account and repository is invented.</remarks>
[Collection(GitServerContainerFixture.Collection)]
public sealed class GitServerContractTests(GitServerContainerFixture git)
{
    private const string MissingCommit = "00000000000000000000000000000000deadbeef";

    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_stand_in_answers_the_repository_script_as_the_real_server_does()
    {
        var real = await ScriptAsync(git.Server(), Guid.NewGuid().ToString("N")[..6]);
        var fake = await ScriptAsync(new FakeGitServer { MissingCommits = { MissingCommit } }, Guid.NewGuid().ToString("N")[..6]);

        fake.Count.ShouldBe(real.Count);
        for (var i = 0; i < real.Count; i++)
        {
            fake[i].ShouldBe(real[i], $"step {i}");
        }
    }

    /// <summary>The script: each step's outcome, written without the names and numbers that differ between two runs.</summary>
    private static async Task<List<string>> ScriptAsync(IGitServer server, string suffix)
    {
        var outcomes = new List<string>();
        async Task StepAsync(string step, Func<Task<string>> act)
        {
            try
            {
                outcomes.Add($"{step}: {await act()}");
            }
            catch (GitServerException e)
            {
                outcomes.Add($"{step}: refused {e.Failure}");
            }
        }

        await server.EnsureOrganizationAsync(None);
        var writer = await server.CreateUserAsync($"writer-{suffix}", $"writer-{suffix}@users.git.invalid", "Invented-" + Guid.NewGuid().ToString("N"), None);
        var reader = await server.CreateUserAsync($"reader-{suffix}", $"reader-{suffix}@users.git.invalid", "Invented-" + Guid.NewGuid().ToString("N"), None);
        string Who(long id) => id == writer.Id ? "writer" : id == reader.Id ? "reader" : "someone";
        var name = $"contract-{suffix}";

        await StepAsync("create", async () =>
        {
            var made = await server.CreateRepositoryAsync(name, "main", None);
            return $"private={made.Private} archived={made.Archived} fork={made.Fork} owner={made.Owner}";
        });
        await StepAsync("create again in other letters", async () => (await server.CreateRepositoryAsync(name.ToUpperInvariant(), "main", None)).Name);
        await StepAsync("create a .git name", async () => (await server.CreateRepositoryAsync(name + "-x.git", "main", None)).Name);
        await StepAsync("rule before collaborators", async () =>
        {
            await server.SetBranchRuleAsync(name, "main", [writer.Id], None);
            var rule = await server.BranchRuleAsync(name, "main", None);
            return $"pushers=[{string.Join(',', rule!.Pushers.Select(Who))}] service={rule.ServiceAccountListed} restricted={rule.PushRestricted}";
        });
        await StepAsync("collaborators", async () =>
        {
            await server.SetCollaboratorAsync(name, writer.Id, GitCollaboration.Write, None);
            await server.SetCollaboratorAsync(name, reader.Id, GitCollaboration.Read, None);
            var listed = await server.ListCollaboratorsAsync(name, None);
            return string.Join(',', listed.OrderBy(c => Who(c.Key)).Select(c => $"{Who(c.Key)}={c.Value}"));
        });
        await StepAsync("an administrator collaborator", async () =>
        {
            await server.SetCollaboratorAsync(name, reader.Id, GitCollaboration.Admin, None);
            return "set";
        });
        await StepAsync("rule naming a reader", async () =>
        {
            await server.SetBranchRuleAsync(name, "main", [writer.Id, reader.Id], None);
            var rule = await server.BranchRuleAsync(name, "main", None);
            return $"pushers=[{string.Join(',', rule!.Pushers.Select(Who).Order())}] service={rule.ServiceAccountListed} unknown={rule.UnknownPushers.Count}";
        });
        await StepAsync("rule of a branch not there yet", async () =>
        {
            await server.SetBranchRuleAsync(name, "later", [], None);
            var rule = await server.BranchRuleAsync(name, "later", None);
            return $"pushers={rule!.Pushers.Count} service={rule.ServiceAccountListed} restricted={rule.PushRestricted}";
        });
        await StepAsync("no rule", async () => (await server.BranchRuleAsync(name, "nowhere", None)) is null ? "none" : "some");
        await StepAsync("collaborator removed", async () =>
        {
            await server.RemoveCollaboratorAsync(name, reader.Id, None);
            return string.Join(',', (await server.ListCollaboratorsAsync(name, None)).Select(c => Who(c.Key)));
        });
        await StepAsync("rule removed", async () =>
        {
            await server.RemoveBranchRuleAsync(name, "main", None);
            return (await server.BranchRuleAsync(name, "main", None)) is null ? "none" : "some";
        });
        await StepAsync("rule removed again", async () =>
        {
            await server.RemoveBranchRuleAsync(name, "main", None);
            return "removed";
        });
        await StepAsync("number of a new repository", async () =>
            $"description={(await server.RepositoryAsync(name, None)).Description ?? "null"}");
        await StepAsync("number written", async () =>
        {
            await server.SetGenerationAsync(name, 41, None);
            var listed = (await server.ListAllRepositoriesAsync(None)).Single(r => r.Name == name).Generation;
            return $"listed={listed} one={(await server.RepositoryAsync(name, None)).Generation}";
        });
        await StepAsync("number written over", async () =>
        {
            await server.SetGenerationAsync(name, 42, None);
            return $"one={(await server.RepositoryAsync(name, None)).Generation}";
        });
        await StepAsync("number of none", async () => (await server.RepositoryAsync(name + "-none", None)).Name);
        await StepAsync("no pushes yet", async () => (await server.ListPushesAsync(name, 0, None)).Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await StepAsync("no tag", async () => await server.TagCommitAsync(name, "silexgis/live/0123abcd/00001", None) ?? "none");
        await StepAsync("a tag on a commit that is not there", async () =>
        {
            await server.CreateTagAsync(name, "silexgis/live/0123abcd/00001", MissingCommit, "Invented tag\n", None);
            return "made";
        });
        await StepAsync("archived", async () =>
        {
            await server.SetArchivedAsync(name, true, None);
            return (await server.ListAllRepositoriesAsync(None)).Single(r => r.Name == name).Archived.ToString();
        });
        await StepAsync("unarchived", async () =>
        {
            await server.SetArchivedAsync(name, false, None);
            return (await server.ListAllRepositoriesAsync(None)).Single(r => r.Name == name).Archived.ToString();
        });
        await StepAsync("deleted", async () =>
        {
            await server.DeleteRepositoryAsync(name, None);
            return (await server.ListAllRepositoriesAsync(None)).Any(r => r.Name == name) ? "there" : "gone";
        });
        await StepAsync("deleted again", async () =>
        {
            await server.DeleteRepositoryAsync(name, None);
            return "deleted";
        });
        await StepAsync("collaborators of none", async () => (await server.ListCollaboratorsAsync(name, None)).Count.ToString(System.Globalization.CultureInfo.InvariantCulture));

        await server.DeleteUserAsync(writer.Id, None);
        await server.DeleteUserAsync(reader.Id, None);
        return outcomes;
    }
}
