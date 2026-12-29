// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.IO.Compression;
using System.Text;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>What the note in a download says besides how to apply it.</summary>
/// <param name="Romanian">Whether it is written in Romanian; in English otherwise.</param>
/// <param name="Repository">The repository's address; null to name only the link.</param>
/// <param name="Branch">The branch read.</param>
/// <param name="Commit">The commit the files were made on.</param>
/// <param name="Trial">How the trial of exactly these files ended; null when they were not tried.</param>
/// <param name="Selected">Whether the model of that trial holds the new survey; null when it cannot be told.</param>
/// <param name="Position">Whether the files give, or may give, the exact position of a cave.</param>
public sealed record JoinNote(
    bool Romanian, string Repository, string Branch, string Commit, PipelineStatus? Trial, bool? Selected, bool Position);

/// <summary>
/// Hands over the changed files kept for a join: as a patch to look at, and as a zip with the files
/// whole, the patch and a note. Only ever those of the join's present request, found by their hash.
/// </summary>
public sealed class PipelineJoinDownloads(PipelineJoinFolders folders)
{
    /// <summary>How much of the patch is shown.</summary>
    public const int ShownBytes = 256 * 1024;

    /// <summary>The changed files of the join's present request, open and checked; null when they are gone or were replaced meanwhile.</summary>
    public async Task<Stream?> OpenAsync(PipelineJoin join, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(join);
        return PipelineJoinBuilds.HasChanges(join)
            ? await JoinChangeSet.OpenAsync(folders.ChangePath(join.Id), join.ChangeSetSha256, ct)
            : null;
    }

    /// <summary>The beginning of the patch as text, and whether it goes on.</summary>
    public static async Task<(string Text, bool Truncated)> PatchAsync(Stream set, CancellationToken ct)
    {
        var text = string.Empty;
        var truncated = false;
        await JoinChangeSet.ReadAsync(
            set,
            async patch =>
            {
                var buffer = new byte[ShownBytes + 1];
                var read = await patch.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
                truncated = read > ShownBytes;

                // Cut at a line, and shown as UTF-8: a file in an older encoding shows some letters as marks.
                var shown = buffer.AsSpan(0, Math.Min(read, ShownBytes));
                var end = truncated ? shown.LastIndexOf((byte)'\n') + 1 : shown.Length;
                text = Encoding.UTF8.GetString(shown[..end]);
            },
            file: null,
            ct);
        return (text, truncated);
    }

    /// <summary>
    /// Writes the zip to <paramref name="target"/>: <c>changed-files/</c>, <c>join.patch</c> and
    /// <c>README.txt</c>. Every name in it comes from the list the check made.
    /// </summary>
    public static async Task WriteZipAsync(Stream set, Stream target, JoinNote note, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(target, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        var read = await JoinChangeSet.ReadAsync(
            set,
            patch => AddAsync(zip, "join.patch", patch, ct),
            (file, content) => AddAsync(zip, "changed-files/" + file.Path, content, ct),
            ct);
        await AddAsync(zip, "README.txt", new MemoryStream(Encoding.UTF8.GetBytes(Text(note, read.Files))), ct);
    }

    public static string NameOf(PipelineJoin join)
    {
        ArgumentNullException.ThrowIfNull(join);
        return $"join-{join.BaseSha![..8]}.zip";
    }

    private static async Task AddAsync(ZipArchive zip, string name, Stream content, CancellationToken ct)
    {
        await using var entry = await zip.CreateEntry(name, CompressionLevel.Fastest).OpenAsync(ct);
        await content.CopyToAsync(entry, ct);
    }

    /// <summary>The note, for whoever puts the files into the repository: no person's name is in it.</summary>
    internal static string Text(JoinNote note, IReadOnlyList<JoinChangedPath> files)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(files);
        var ro = note.Romanian;
        var text = new StringBuilder();
        void Line(string english, string romanian) => text.Append(ro ? romanian : english).Append("\r\n");

        Line("Changed files that join a survey to a Therion project", "Fișiere modificate care racordează o topografie la un proiect Therion");
        text.Append("\r\n");
        Line($"Repository: {note.Repository}", $"Depozit: {note.Repository}");
        Line($"Branch: {note.Branch}", $"Ramură: {note.Branch}");
        Line($"Made on commit: {note.Commit}", $"Făcute pe commitul: {note.Commit}");
        text.Append("\r\n");
        Line(
            note.Trial switch
            {
                PipelineStatus.Succeeded when note.Selected == false =>
                    "Tried with a build, which ended well, but does NOT hold the new survey: the project's configuration does not select it. The build says nothing of whether the join is right.",
                PipelineStatus.Succeeded => "Tried with a build, which ended well.",
                PipelineStatus.Failed => "Tried with a build, which FAILED. Look at the build before you use these files.",
                _ => "Not tried with a build.",
            },
            note.Trial switch
            {
                PipelineStatus.Succeeded when note.Selected == false =>
                    "Încercate cu o construire, care s-a terminat cu bine, dar NU cuprinde topografia nouă: configurația proiectului nu o selectează. Construirea nu spune nimic despre cât de corectă e racordarea.",
                PipelineStatus.Succeeded => "Încercate cu o construire, care s-a terminat cu bine.",
                PipelineStatus.Failed => "Încercate cu o construire, care A EȘUAT. Uită-te la construire înainte să folosești fișierele.",
                _ => "Neîncercate cu o construire.",
            });
        if (note.Position)
        {
            text.Append("\r\n");
            Line(
                "These files give the exact position of a cave. Everyone who can read the repository will be able to read it.",
                "Aceste fișiere dau poziția exactă a unei peșteri. Oricine poate citi depozitul o va putea citi.");
        }

        text.Append("\r\n");
        Line("Files:", "Fișiere:");
        foreach (var file in files)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {(file.New ? "+" : "*")} {file.Path}\r\n");
        }

        Line("  (+ new, * changed)", "  (+ nou, * modificat)");
        text.Append("\r\n");
        Line("How to use them, one way or the other:", "Cum le folosești, într-un fel sau în celălalt:");
        Line(
            "  1. In a clone of the repository, on that branch:  git apply join.patch",
            "  1. Într-o clonă a depozitului, pe acea ramură:  git apply join.patch");
        Line(
            "  2. Or copy what is in changed-files over the repository's folder. If the branch has newer commits than the one above, use the patch: copying would undo what they changed in the same files.",
            "  2. Sau copiază conținutul folderului changed-files peste folderul depozitului. Dacă ramura are commituri mai noi decât cel de mai sus, folosește patch-ul: copierea ar anula ce au schimbat ele în aceleași fișiere.");
        Line("Then look at the change, commit it and push it. SilexGIS wrote nothing to the repository.", "Apoi verifică schimbarea, fă commit și push. SilexGIS nu a scris nimic în depozit.");
        return text.ToString();
    }
}
