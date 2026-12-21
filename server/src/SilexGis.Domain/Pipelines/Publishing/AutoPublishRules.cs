// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>What a link's publishing mode says about one release.</summary>
public enum AutoPublishGateKind
{
    /// <summary>The mode publishes it automatically, if nothing else stops it.</summary>
    Publish,

    /// <summary>It waits for somebody to publish it; nothing is wrong.</summary>
    Wait,

    /// <summary>It waits, and automatic publishing is marked paused with the gate's code.</summary>
    Pause,
}

/// <summary>What a link's publishing mode says about one release, and the code of a pause.</summary>
public sealed record AutoPublishGate(AutoPublishGateKind Kind, string? Code = null)
{
    public static AutoPublishGate Publish { get; } = new(AutoPublishGateKind.Publish);

    public static AutoPublishGate Wait { get; } = new(AutoPublishGateKind.Wait);
}

/// <summary>
/// The parts of automatic publishing that are decided from facts alone: whether the mode takes a
/// release at all, and whether what the plan of that release asks may be given by the agreement
/// the account automatic publishing runs as gave when it switched it on.
/// </summary>
/// <remarks>
/// <para>
/// Automatic publishing writes a cave in one person's name, with the powers that person agreed to
/// once. That standing agreement is narrower than a person ticking a box at a publication: it never
/// takes the current mark from a model somebody chose or another repository holds, never writes a
/// figure of the record over a value it did not write, never replaces a thing somebody changed by
/// hand since the pipeline wrote it, and — once the link has published
/// automatically since the mode was switched on — creates nothing at all. A definition that renames
/// its outputs would otherwise make a new thing per name at every change, in that person's name, with
/// nobody in SilexGIS having made the change.
/// </para>
/// </remarks>
public static class AutoPublishRules
{
    /// <summary>
    /// Whether <paramref name="mode"/> publishes a release that reached its branch as
    /// <paramref name="origin"/> says: every build, when this server offers that; after an approval,
    /// a release that was approved; by hand, none.
    /// </summary>
    /// <param name="mode">The link's mode.</param>
    /// <param name="everyBuildOffered">Whether this server offers publishing every build.</param>
    /// <param name="origin">How the release's commit reached the branch.</param>
    public static AutoPublishGate ModeGate(PipelinePublishMode mode, bool everyBuildOffered, PipelineReleaseOrigin origin) => mode switch
    {
        // Switched off under a link set so: the link waits, and the card says why.
        PipelinePublishMode.EveryBuild => everyBuildOffered ? AutoPublishGate.Publish : new(AutoPublishGateKind.Pause, PublishCodes.ModeNotOffered),
        PipelinePublishMode.AfterApproval => origin == PipelineReleaseOrigin.Approved ? AutoPublishGate.Publish : AutoPublishGate.Wait,
        _ => AutoPublishGate.Wait,
    };

    /// <summary>
    /// Whether <paramref name="mode"/> publishes anything automatically.
    /// </summary>
    public static bool IsAutomatic(PipelinePublishMode mode) => mode != PipelinePublishMode.Manual;

    /// <summary>
    /// Whether an automatic publication may still be applied as it was decided: the link still
    /// publishes automatically, as the account the publication was made in the name of, and still
    /// with every power that publication counts on. Switched off, taken over by somebody else, or
    /// agreed to less since, it is not applied — whoever changed the mode decided against it.
    /// </summary>
    /// <param name="mode">The link's mode now.</param>
    /// <param name="runsAs">The account automatic publishing runs as now.</param>
    /// <param name="agreedNow">The powers that account has agreed to now.</param>
    /// <param name="publishedBy">The account the publication was made in the name of.</param>
    /// <param name="acknowledged">The powers the publication was made with.</param>
    public static bool StillAutomaticAs(
        PipelinePublishMode mode,
        Guid? runsAs,
        IReadOnlyCollection<string> agreedNow,
        Guid? publishedBy,
        IReadOnlyCollection<string> acknowledged)
    {
        ArgumentNullException.ThrowIfNull(agreedNow);
        ArgumentNullException.ThrowIfNull(acknowledged);
        return IsAutomatic(mode)
            && runsAs is { } by
            && by == publishedBy
            && acknowledged.All(p => agreedNow.Contains(p, StringComparer.Ordinal));
    }

    /// <summary>
    /// What stops a plan being published on a standing agreement: <see cref="PublishCodes.ChangedByHand"/>
    /// when it would replace something a person changed by hand since the pipeline wrote it;
    /// <see cref="PublishCodes.NewPower"/> when it would create anything after the link's first
    /// automatic publication since the mode was switched on, or when it asks a power a standing
    /// agreement may not give or that was not agreed to; null when nothing does.
    /// </summary>
    /// <remarks>
    /// Asked by the follow-up that decides to publish a release, again by the job before it stages
    /// anything, and once more on the plan made under the link's lock: what a person does between
    /// the decision and the apply is held to the same limits as what was there when it was decided.
    /// </remarks>
    /// <param name="plan">The plan, made for an automatic publication.</param>
    /// <param name="agreed">The powers agreed to when automatic publishing was switched on.</param>
    /// <param name="publishedSinceSwitch">Whether the link has published automatically since then.</param>
    public static string? StandingRefusal(PublishPlan plan, IReadOnlySet<string> agreed, bool publishedSinceSwitch)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(agreed);

        // A corrected revision somebody uploaded, a sheet's picture somebody replaced: replaced only
        // by a person who is shown it will be, never unseen by a standing agreement.
        if (plan.Actions.Any(a => a.ChangedByHand))
        {
            return PublishCodes.ChangedByHand;
        }

        // Anything new — a document as much as a sheet — once the first automatic publication is made.
        if (publishedSinceSwitch && plan.Actions.Any(a => a.Kind == PublishActionKind.Create))
        {
            return PublishCodes.NewPower;
        }

        return plan.PowersAsked.Any(p => !p.StandingMayGive || !agreed.Contains(p.Name))
            ? PublishCodes.NewPower
            : null;
    }
}
