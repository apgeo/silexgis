// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import.TrackingCsv;

namespace SilexGis.Domain.Pipelines.Data;

/// <summary>Who a survey's name was taken for: one roster person and the rung that found them, several, or nobody.</summary>
/// <param name="Match">Matched, ambiguous or unmatched.</param>
/// <param name="Person">The one person, when matched.</param>
/// <param name="Rung">How the one person was found, when matched.</param>
public readonly record struct SurveyPersonMatch(PipelineSurveyMatch Match, Guid? Person, PipelineSurveyMatchRung? Rung)
{
    /// <summary>Whether the match is on the whole name — the only kind bound several at a time.</summary>
    public bool IsWholeName =>
        Match == PipelineSurveyMatch.Matched
        && Rung is PipelineSurveyMatchRung.FullName or PipelineSurveyMatchRung.FullNameAnyOrder;
}

/// <summary>
/// Matches a name a survey gives — the given name and the surname as the export wrote them — against
/// the roster, by the ladder the tracking import matches a sheet's names with. There is no second
/// ladder: what counts as the same person is that one rule's, and this only says which rung found
/// the person.
/// </summary>
public static class SurveyPeopleMatch
{
    /// <summary>Who <paramref name="given"/> and <paramref name="surname"/> answer to on <paramref name="roster"/>.</summary>
    /// <param name="roster">Each person under each name they go by — full name, short name — with one key.</param>
    public static SurveyPersonMatch Match(string? given, string? surname, IReadOnlyList<(Guid Key, string? Name)> roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var written = string.Join(' ', new[] { given, surname }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
        var hits = CaverNameLadder.Match(written, roster);
        return hits switch
        {
            [] => new SurveyPersonMatch(PipelineSurveyMatch.Unmatched, null, null),
            [var only] => new SurveyPersonMatch(PipelineSurveyMatch.Matched, only.Key, RungOf(only.By)),
            _ => new SurveyPersonMatch(PipelineSurveyMatch.Ambiguous, null, null),
        };
    }

    private static PipelineSurveyMatchRung RungOf(CaverNameLadder.Rung rung) => rung switch
    {
        CaverNameLadder.Rung.FullName => PipelineSurveyMatchRung.FullName,
        CaverNameLadder.Rung.FullNameAnyOrder => PipelineSurveyMatchRung.FullNameAnyOrder,
        CaverNameLadder.Rung.GivenNameAndInitial => PipelineSurveyMatchRung.GivenAndInitial,
        CaverNameLadder.Rung.InitialAndSurname => PipelineSurveyMatchRung.InitialAndSurname,
        CaverNameLadder.Rung.GivenName => PipelineSurveyMatchRung.GivenName,
        _ => throw new ArgumentOutOfRangeException(nameof(rung), rung, "A rung of the ladder this does not know."),
    };
}
