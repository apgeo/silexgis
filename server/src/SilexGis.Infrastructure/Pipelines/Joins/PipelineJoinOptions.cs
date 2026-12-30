// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Joining a survey of SilexGIS to a Therion project in a linked repository: whether it is offered,
/// how long a prepared join is kept, and how many somebody may have open.
/// </summary>
public sealed class PipelineJoinOptions
{
    public const string SectionName = "Pipeline:Joins";

    /// <summary>Whether joining is offered. Off as well wherever repository builds are off.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How long a join is kept after its last change, in days, with its trial builds; held to one to 90.</summary>
    public int KeepDays { get; set; } = 7;

    /// <summary>How many joins one person may have open; held to one to 50.</summary>
    public int MaxOpenPerPerson { get; set; } = 3;

    /// <summary>How many joins may be open on one linked repository; held to one to 200.</summary>
    public int MaxOpenPerProject { get; set; } = 10;

    /// <summary>How long reading the repository and the survey may take, in seconds, beside the fetch itself; held to 5 to 3600.</summary>
    public int PrepareTimeoutSeconds { get; set; } = 120;

    /// <summary>How long one check may take, in seconds; held to 5 to 3600.</summary>
    public int CheckTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// How many words the project and the survey may have together, a file read twice counted twice, to
    /// be read for a join; held to 10,000 to 20,000,000. A shot is about six.
    /// </summary>
    public int MaxWords { get; set; } = 2_000_000;

    /// <summary>Whether a survey may be joined to a linked repository here: repositories are built, and joining is on.</summary>
    public static bool Offered(PipelineOptions pipelines, PipelineJoinOptions joins)
    {
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentNullException.ThrowIfNull(joins);
        return pipelines.Enabled && joins.Enabled;
    }

    /// <summary><see cref="KeepDays"/>, held to one to 90.</summary>
    public TimeSpan Keep => TimeSpan.FromDays(Math.Clamp(KeepDays, 1, 90));

    /// <summary><see cref="MaxOpenPerPerson"/>, held to one to 50.</summary>
    public int EffectiveMaxOpenPerPerson => Math.Clamp(MaxOpenPerPerson, 1, 50);

    /// <summary><see cref="MaxOpenPerProject"/>, held to one to 200.</summary>
    public int EffectiveMaxOpenPerProject => Math.Clamp(MaxOpenPerProject, 1, 200);

    /// <summary><see cref="PrepareTimeoutSeconds"/>, held to 5 to 3600.</summary>
    public TimeSpan PrepareTimeout => TimeSpan.FromSeconds(Math.Clamp(PrepareTimeoutSeconds, 5, 3600));

    /// <summary><see cref="CheckTimeoutSeconds"/>, held to 5 to 3600.</summary>
    public TimeSpan CheckTimeout => TimeSpan.FromSeconds(Math.Clamp(CheckTimeoutSeconds, 5, 3600));

    /// <summary>What a reading is held to, with <see cref="MaxWords"/> in it.</summary>
    public JoinLimits Limits => JoinLimits.Default with { ReadWords = Math.Clamp(MaxWords, 10_000, 20_000_000) };
}
