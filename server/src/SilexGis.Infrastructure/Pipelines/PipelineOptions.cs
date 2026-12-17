// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// The repository builds: whether this installation offers them, how often watched branches are
/// looked at, and the bounds on what one build may fetch.
/// </summary>
/// <remarks>
/// Experimental and off unless switched on. Builds compile with the installation's survey
/// compiler, so a build needs that too; without it a build is fetched and archived and says it
/// was not compiled, as an upload does.
/// </remarks>
public sealed class PipelineOptions
{
    public const string SectionName = "Pipeline";

    /// <summary>Whether repository builds are offered. Off, their routes answer not-found and nothing is watched.</summary>
    public bool Enabled { get; set; }

    /// <summary>How often the watched branches are looked at. Zero or negative watches nothing; builds are then only asked for.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long one call to git may take before it is stopped.</summary>
    public TimeSpan GitTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The most one commit's files may hold, unpacked. The same bound the survey compiler's
    /// service puts on a project, so a commit that fits here fits there.
    /// </summary>
    public long MaxRepositoryBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>The most files one commit may hold.</summary>
    public int MaxRepositoryFiles { get; set; } = 20_000;

    /// <summary>
    /// Whether a repository may be named by a path on this server (<c>file://</c>) as well as by
    /// an <c>https://</c> address. Off: a path would let whoever links a repository read any
    /// repository the application's account can. For a mirror kept on the same machine, and for
    /// tests.
    /// </summary>
    public bool AllowLocalRepositories { get; set; }

    /// <summary>
    /// Whether an https address may name a host on this server's own networks (loopback, private,
    /// link-local, shared). Off: a build cannot be used to look into the network the server sits
    /// in. For a git server kept on the same network.
    /// </summary>
    public bool AllowPrivateAddresses { get; set; }

    /// <summary>The scale drawings are made at when a project names none, as 1 to this.</summary>
    public int DefaultScale { get; set; } = 500;
}
