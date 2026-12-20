// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Told when the reading of a survey model has ended, either way — so that whatever put the model's
/// file in place learns how it went without the reading knowing who that was.
/// </summary>
public interface ISurveyModelReadObserver
{
    /// <summary>Called once per reading, after it has ended.</summary>
    /// <param name="modelId">The model read.</param>
    /// <param name="succeeded">Whether its file could be read.</param>
    /// <param name="ct">Stops the call.</param>
    Task ReadEndedAsync(Guid modelId, bool succeeded, CancellationToken ct);
}
