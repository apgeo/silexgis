// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Gives a survey model a new file in place, and asks for the reading a model's new file needs. The
/// one home of both, shared by a survey upload run again and by a repository's publication, so the
/// two cannot come to treat a replaced model differently.
/// </summary>
/// <remarks>
/// <para>
/// A model's file is a revision of the model's own document: replacing it stacks a new revision,
/// moves the model onto its file and queues the reading again. The model keeps its id, name,
/// description, placement and estimated-passage settings — everything a person set on it, and
/// everything that names it: station links, a phone's copy, a viewer's address.
/// </para>
/// <para>
/// Only the Therion model is read into stations and legs, and only when it has a position to be
/// placed at; the Survex model is kept for download and the viewer. A model that holds a reading
/// goes on saying it is ready while its new file is read.
/// </para>
/// </remarks>
public sealed class SurveyModelFiles(SilexGisDbContext db, DocumentWriteService documents)
{
    /// <summary>What a Therion model with no position says instead of being read.</summary>
    public const string UnplacedNote =
        "Not read: the survey is fixed to no position, so its coordinates are local and cannot be placed. "
        + "Fix a station in the survey and upload it again.";

    /// <summary>What a Therion model in a coordinate system this server cannot convert says instead of being read.</summary>
    public const string CrsUnknownNote =
        "Not read: the survey's coordinate system is one this server cannot convert, so its model cannot be placed. "
        + "Give the survey a coordinate system with an EPSG code and upload it again.";

    /// <summary>
    /// Gives <paramref name="model"/> <paramref name="content"/> as a new revision of its document, and
    /// queues the reading of it. The model is tracked; the caller saves it.
    /// </summary>
    /// <param name="model">The model, tracked.</param>
    /// <param name="content">The new file, already in the file store.</param>
    /// <param name="sourceEpsg">The coordinate system a Therion model's file is written in; null when it has none or none known.</param>
    /// <param name="coordinateSystemUnknown">Whether it names a coordinate system no EPSG code is known for.</param>
    /// <param name="by">Who gives it the file.</param>
    /// <param name="ct">Stops the work.</param>
    /// <exception cref="DocumentWriteException"><c>file.not_head</c> when the model's file is no longer its document's current revision.</exception>
    public async Task<DocumentFile> ReplaceAsync(
        SurveyModel model, StoredContent content, int? sourceEpsg, bool coordinateSystemUnknown, Guid? by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(content);
        // The head of the model's document, which is the model's file unless somebody stacked a
        // revision onto the document without moving the model; the new file goes on top either way.
        var versionId = await (
                from file in db.StoredFiles.AsNoTracking()
                where file.Id == model.FileId
                join held in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals held.Id
                join head in db.DocumentVersions.AsNoTracking() on held.DocumentId equals head.DocumentId
                where head.IsCurrent
                select (Guid?)head.Id)
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("A survey model's file belongs to no document with a current revision.");
        var revision = await documents.AddVersionAsync(versionId, content, by, ct);
        model.FileId = revision.File.Id;
        model.SourceEpsg = model.Format == SurveyModelFormat.Lox ? sourceEpsg : null;
        await QueueReadingAsync(model, sourceEpsg, coordinateSystemUnknown, againIfReading: true, ct);
        return revision;
    }

    /// <summary>
    /// What happens to a model's file next. A Therion model with a position is queued to be read — a
    /// first reading for a new model, another for a new file; one with no position, or a position in
    /// a system nobody here knows, is marked as not read and says why. A Survex model is ready as it
    /// is. The model is tracked; the caller saves it with the job.
    /// </summary>
    /// <param name="model">The model, tracked.</param>
    /// <param name="sourceEpsg">The coordinate system its file is written in, when known.</param>
    /// <param name="coordinateSystemUnknown">Whether it names one no EPSG code is known for.</param>
    /// <param name="againIfReading">True for a new file of a model that may hold a reading already.</param>
    /// <param name="ct">Stops the work.</param>
    public async Task QueueReadingAsync(
        SurveyModel model, int? sourceEpsg, bool coordinateSystemUnknown, bool againIfReading, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Format != SurveyModelFormat.Lox)
        {
            model.Status = SurveyModelStatus.Ready;
            model.ProcessingError = null;
            return;
        }

        if (sourceEpsg is null)
        {
            model.Status = SurveyModelStatus.Failed;
            model.ProcessingError = coordinateSystemUnknown ? CrsUnknownNote : UnplacedNote;
            return;
        }

        model.SourceEpsg = sourceEpsg;

        // No requester: whoever put the file there is told by their own page how it went.
        if (!againIfReading)
        {
            SurveyModelReading.QueueFirst(db, model, requestedBy: null);
            return;
        }

        // A reading already waiting reads the model's file as it is when it runs: the new one. Its
        // status is left as it is — a model that holds a reading still holds it, and one waiting
        // or being read for the first time still is.
        if (!(await SurveyModelReading.OutstandingAsync(db, ct)).Contains(model.Id))
        {
            SurveyModelReading.QueueForNewFile(db, model, requestedBy: null);
        }
    }
}
