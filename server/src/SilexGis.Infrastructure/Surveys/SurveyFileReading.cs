// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using Therion.CaveGeometry;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Reads a stored line-plot file into the model everything measured from it is built on. One home,
/// so that a second reader of the same file — the check of its figures by another implementation —
/// starts from exactly what the first one read.
/// </summary>
public static class SurveyFileReading
{
    /// <summary>
    /// The file a survey's network figures were measured over, which is not always the one its model
    /// names: a new file is in place before it is read. Null when it is gone.
    /// </summary>
    public static Task<StoredFile?> MeasuredFileAsync(SilexGisDbContext db, SurveyTopology measured, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(measured);
        return measured.MeasuredFileId is { } id
            ? db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct)
            : db.SurveyModels.AsNoTracking()
                .Where(m => m.Id == measured.SurveyModelId)
                .Join(db.StoredFiles, m => m.FileId, f => f.Id, (_, f) => f)
                .FirstOrDefaultAsync(ct);
    }

    /// <summary>Reads the file into the model everything is measured from.</summary>
    /// <exception cref="SurveySourceException">
    /// The file is not one that can be read, or holds a drawing rather than a record of passages; the
    /// message is written for the person holding the file.
    /// </exception>
    public static async Task<CaveModel> ReadAsync(IFileStore fileStore, StoredFile upload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(upload);

        byte[] bytes;
        await using (var input = await fileStore.OpenReadAsync(upload.StoragePath, ct))
        {
            using var buffer = new MemoryStream();
            await input.CopyToAsync(buffer, ct);
            bytes = buffer.ToArray();
        }

        CaveModel model;
        try
        {
            model = CaveModelReader.Read(bytes, upload.OriginalName);
        }
        catch (CaveFileFormatException e)
        {
            // The reader's own reason for refusing a file is written for the person holding it,
            // and it is more specific than anything that could be said here.
            throw new SurveySourceException(e.Message);
        }

        // A drawing of a cave is not a record of where its passages are, and every figure taken
        // from the geometry afterwards would describe the drawing. The rule and the reasoning live
        // beside the exception it throws.
        SurveySourceRules.EnsureIsPlanView(model);

        return model;
    }
}
