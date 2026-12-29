// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.CompilerServices;
using SilexGis.Domain.Pipelines.Joins;
using Therion.Syntax;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Which file a line of a survey brings in: the one answer, for the scan that counts the files, for
/// the outline that goes through them and for the library's reader.
/// </summary>
/// <remarks>
/// The parser takes the quotes off a file's name, and the readers take them off once more. For a name
/// that still begins with one after the first time, as in <c>input """a.th"""</c>, the two disagree on
/// which file is meant — and a file only the readers find is a file nobody counted. No project needs
/// such a name, so a line with one is refused; for every other name taking the quotes off again
/// changes nothing.
/// </remarks>
internal static class JoinReads
{
    /// <summary>What the lines of a file name, wherever in it they stand, as the readers take it.</summary>
    /// <exception cref="JoinRefusal">A name begins with a quote.</exception>
    public static IEnumerable<string> NamesIn(TherionFile file, string path) =>
        SourceGraph.DependencyTokenSites(file).Select(t => NameOf(t.Token, path));

    /// <summary>What an <c>input</c> line of the file <paramref name="path"/> names.</summary>
    /// <exception cref="JoinRefusal">The name begins with a quote.</exception>
    public static string NameOf(InputCommand input, string path) => NameOf(input.Path, path);

    /// <summary>
    /// The full path a name in the file <paramref name="fullPath"/> stands for: that of a file the side
    /// has when there is one, else the one it would have; null for what is no path at all.
    /// </summary>
    public static string? Resolve(string name, string fullPath, JoinTree tree, string root) =>
        SourceGraph.ResolveDependencyToken(
            name, Path.GetDirectoryName(fullPath)!, full => JoinScan.RelativeOf(root, full) is { } path && tree.Has(path));

    private static string NameOf(string token, string path) =>
        token.StartsWith('"') ? throw new JoinRefusal(JoinCodes.OutsideReference, path) : token;
}

/// <summary>
/// Counts what one going through of a side opens, against what the scan worked out it would.
/// </summary>
/// <remarks>
/// The scan's sums say that no reading is too long or too deep. This does not rest on them: should a
/// reader ever follow a line otherwise than the scan did, it ends here with a code, at the first file
/// too many or before the stack is used up, and not with the process.
/// </remarks>
/// <param name="counted">How many files the scan says are opened (<see cref="JoinScan.Openings"/>).</param>
/// <param name="ct">Tells that the reading was given up.</param>
internal sealed class JoinOpenings(long counted, CancellationToken ct)
{
    /// <summary>
    /// The stack that has to be left when a file is opened: what the parser takes for one file with as
    /// many blocks inside each other as one may have (<see cref="JoinLimits.OpenBlocks"/>), measured at
    /// under 384 KiB, with room to spare. The runtime's own question asks for far less.
    /// </summary>
    private const int RoomBytes = 512 * 1024;

    private const int PageBytes = 32 * 1024;

    private long opened;

    /// <summary>How many files were opened.</summary>
    public long Opened => opened;

    /// <summary>Called before a file is opened, one that is not there included.</summary>
    /// <exception cref="JoinRefusal">It is one more than the scan counted, or the stack is nearly used up.</exception>
    /// <exception cref="OperationCanceledException">The reading was given up.</exception>
    public void Open(string? path)
    {
        ct.ThrowIfCancellationRequested();
        if (!HasRoom(RoomBytes))
        {
            throw new JoinRefusal(JoinCodes.TooDeep, path);
        }

        if (++opened > counted)
        {
            throw new JoinRefusal(JoinCodes.TooManyReads, path);
        }
    }

    /// <summary>Called at every level of a method that calls itself.</summary>
    /// <exception cref="JoinRefusal">The stack is nearly used up.</exception>
    public static void EnterLevel(string? path)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new JoinRefusal(JoinCodes.TooDeep, path);
        }
    }

    /// <summary>Whether so much of the stack is left, found by taking it a little at a time, each only after the runtime said there is more.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasRoom(int bytes)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            return false;
        }

        if (bytes <= 0)
        {
            return true;
        }

        Span<byte> page = stackalloc byte[PageBytes];
        return HasRoom(bytes - PageBytes) && page[0] == 0;
    }
}
