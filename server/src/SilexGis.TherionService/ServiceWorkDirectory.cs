// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.TherionService;

/// <summary>
/// The service's work directory: <c>tar/</c>, where each project sent as a tar is unpacked into a
/// directory of its own; <c>path/</c>, where the application makes a directory per path-mode run in
/// the volume both share; and the volume's id, by which the application tells that it sees the same
/// volume as the service.
/// </summary>
/// <remarks>
/// Prepared once, when the service starts. No compile is running in a container that has just
/// started, so whatever a run left is nobody's: everything under <c>tar/</c> is removed, and so is
/// the <c>project</c> of every path-mode run — a project the application wrote and had not yet asked
/// a compile for goes with them, and its step is tried again. What a path-mode run's directory holds
/// besides its project is the application's to remove, once it has asked.
/// </remarks>
public sealed class ServiceWorkDirectory
{
    private ServiceWorkDirectory(string? root, string? volumeId)
    {
        Root = root;
        VolumeId = volumeId;
    }

    /// <summary>The work directory, in full; null when none is configured.</summary>
    public string? Root { get; }

    /// <summary>The volume's id, 32 lower-case hexadecimal digits; null without a work directory.</summary>
    public string? VolumeId { get; }

    /// <summary>Where tar-mode runs are unpacked.</summary>
    public string? TarRoot => Root is null ? null : Path.Combine(Root, SurveyCompilerServiceProtocol.TarFolder);

    /// <summary>Where path-mode runs lie.</summary>
    public string? PathRoot => Root is null ? null : Path.Combine(Root, SurveyCompilerServiceProtocol.PathFolder);

    /// <summary>The directory of the path-mode run <paramref name="run"/>, a name already checked.</summary>
    public string RunDirectory(string run) =>
        Path.Combine(PathRoot ?? throw new InvalidOperationException("The service has no work directory."), run);

    /// <summary>Makes the work directory ready as the service starts: see the class remarks.</summary>
    public static ServiceWorkDirectory Prepare(string? workDir, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(workDir))
        {
            return new ServiceWorkDirectory(null, null);
        }

        var root = Path.GetFullPath(workDir);
        Directory.CreateDirectory(root);
        var tar = Path.Combine(root, SurveyCompilerServiceProtocol.TarFolder);
        var path = Path.Combine(root, SurveyCompilerServiceProtocol.PathFolder);
        // A compile may have taken their owner's rights from the folders of the volume, which its
        // account owns: given back before anything here reads them, or the service could not start.
        UntrustedFiles.RestoreOwnerRights(root, root);
        foreach (var folder in new[] { tar, path })
        {
            if (UntrustedFiles.IsLink(folder))
            {
                File.Delete(folder);
            }

            Directory.CreateDirectory(folder);
            UntrustedFiles.RestoreOwnerRights(root, folder);
        }

        var left = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(tar))
        {
            left += UntrustedFiles.DeleteTree(entry) ? 0 : 1;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            // A link is the application's mistake or nobody's: removed, never followed.
            UntrustedFiles.RestoreOwnerRights(path, entry);
            var target = UntrustedFiles.IsLink(entry) || !Directory.Exists(entry)
                ? entry
                : Path.Combine(entry, SurveyCompilerServiceProtocol.ProjectFolder);
            left += UntrustedFiles.DeleteTree(target) ? 0 : 1;
        }

        if (left > 0)
        {
            logger.LogWarning("{Count} runs left in the work directory by an earlier start could not be removed whole", left);
        }

        return new ServiceWorkDirectory(root, ReadOrCreateVolumeId(root));
    }

    /// <summary>
    /// The id in <c>.volume-id</c>, made and written once, by rename, when it is missing or is not an
    /// id: a new volume gets a new id, and one that keeps its files keeps its id.
    /// </summary>
    private static string ReadOrCreateVolumeId(string root)
    {
        var file = Path.Combine(root, SurveyCompilerServiceProtocol.VolumeIdFile);
        UntrustedFiles.RestoreOwnerFileRights(file);
        if (Read(file) is { } kept)
        {
            return kept;
        }

        var made = Guid.NewGuid().ToString("N");
        var part = file + "." + Guid.NewGuid().ToString("N") + ".part";
        File.WriteAllText(part, made);
        try
        {
            UntrustedFiles.DeleteTree(file);
            File.Move(part, file);
            return made;
        }
        catch (IOException)
        {
            // Written meanwhile by another start over the same volume: that one stands.
            File.Delete(part);
            return Read(file) ?? throw new InvalidOperationException("The work directory's volume id could not be written.");
        }
    }

    private static string? Read(string file)
    {
        if (UntrustedFiles.IsLink(file) || !File.Exists(file))
        {
            return null;
        }

        using var stream = UntrustedFiles.OpenRegularFile(file);
        if (stream is null || stream.Length > 64)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd().Trim();
        return SurveyCompilerServiceProtocol.IsRunName(text) ? text : null;
    }
}
