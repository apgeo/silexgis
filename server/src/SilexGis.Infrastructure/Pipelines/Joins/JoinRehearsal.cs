// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Joins;
using Therion.Workspace.Flatten;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Lets the library's reader go through a side once with every opening of a file passing through here,
/// and answers which files it opened.
/// </summary>
/// <remarks>
/// <para>
/// The reader a side is read with takes its files as a whole and cannot be stopped or counted. The
/// library's flattener begins with the very same reader and asks for each file when it opens it. So
/// that one goes first, over the same texts: what it opens is counted, a sign to stop is seen, and the
/// stack is looked at; and what it got through, the other gets through in the same steps.
/// </para>
/// <para>
/// Only the reading of it is wanted. The configuration it is started on names the side's first file and
/// then one that is never read: being asked for that one says that the reading is over, and ends it.
/// </para>
/// </remarks>
internal static class JoinRehearsal
{
    /// <param name="files">The files there are for the reader, of those the scan read.</param>
    /// <exception cref="JoinRefusal">More is opened than the scan counted, or files open each other too deep.</exception>
    public static IReadOnlySet<string> Of(JoinScan scan, IReadOnlySet<string> files, JoinOpenings openings)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(files);

        // Beside the side's root and not in it, so that no file of the side can have these names.
        var first = scan.Root + ".reading.thconfig";
        var last = scan.Root + ".read.thconfig";
        var opened = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            SurveyFlattener.Flatten(first, options: null, new FlattenFileSource(Read, Has));
        }
        catch (ReadThroughException) when (opened.Contains(scan.Entry))
        {
            return opened;
        }

        throw new JoinRefusal(JoinCodes.Unexpected, scan.Entry);

        string? Read(string full)
        {
            if (full == first)
            {
                return $"source {Quoted(JoinScan.FullOf(scan.Root, scan.Entry))}\nsource {Quoted(last)}\n";
            }

            if (full == last)
            {
                throw new ReadThroughException();
            }

            var path = JoinScan.RelativeOf(scan.Root, full);
            openings.Open(path);
            if (path is null || !files.Contains(path))
            {
                return null;
            }

            opened.Add(path);
            return scan.Sources[path].Text.Text;
        }

        bool Has(string full) => full == last || (JoinScan.RelativeOf(scan.Root, full) is { } path && files.Contains(path));
    }

    private static string Quoted(string path) => "\"" + path.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>The reader has come to the end of the side.</summary>
    private sealed class ReadThroughException : Exception;
}
