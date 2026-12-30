// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// The words of everything a reading for a join would take in, a file counted as often as it is read,
/// before any parser is given a letter of it.
/// </summary>
/// <remarks>
/// What the readers hold of a survey is many times its text, and an application that asks for more
/// memory than there is ends with everything else it is doing. So a reading that would need too much
/// is not begun. Which files a file brings in is read off its lines here, since a parser is what is
/// to be spared; a name this finds and the parser does not, or the other way about, makes the count a
/// little wrong and no more, because <see cref="JoinScan"/> counts again as it goes and stops at the
/// same number.
/// </remarks>
internal static class JoinWords
{
    /// <summary>
    /// The memory counted for each word, in bytes. With the <see cref="Share"/> below, two million words
    /// ask for 1.4 GB that the application may still take. Measured on the worst of the files tried, all
    /// shots, their check goes through with that and runs out of memory with 1 GB.
    /// <para>
    /// A check reads three times: the project, the survey, and the project with the survey in it. The
    /// last has the words of the first two together and is read once what they made is let go, so the
    /// two sides counted together are the most that is held at once, and the whole check was measured.
    /// </para>
    /// </summary>
    public const int BytesPerWord = 512;

    /// <summary>What of the memory the application may still take is left to a reading: three quarters.</summary>
    private const double Share = 0.75;

    /// <summary>
    /// Refuses a reading of the sides together that is above the number of words set, or that this
    /// application has not the memory for.
    /// </summary>
    /// <exception cref="JoinRefusal">It is, or a file alone is outside the limits.</exception>
    public static void Check(IEnumerable<(JoinTree Tree, string Entry)> sides, string root, JoinLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sides);
        ArgumentNullException.ThrowIfNull(limits);
        double once = 0;
        double read = 0;
        foreach (var (tree, entry) in sides)
        {
            var count = Count(tree, entry, root, limits, ct);
            once += count.Once;
            read += count.AsRead;
        }

        if (read > limits.ReadWords)
        {
            throw new JoinRefusal(once > limits.ReadWords ? JoinCodes.TooLarge : JoinCodes.TooManyReads);
        }

        if (read * BytesPerWord > limits.MemoryBytes())
        {
            // What an earlier reading left behind counts as held until it is tidied up.
            GC.Collect();
            if (read * BytesPerWord > limits.MemoryBytes())
            {
                throw new JoinRefusal(JoinCodes.NotEnoughMemory);
            }
        }
    }

    /// <summary>
    /// The memory a reading may take now: a share of what the runtime may give the application — the
    /// limit of its container, or the machine's own memory where it has none — less what it holds.
    /// </summary>
    public static long MemoryForAReading()
    {
        var memory = GC.GetGCMemoryInfo();
        return (long)(Math.Max(0, memory.TotalAvailableMemoryBytes - memory.HeapSizeBytes) * Share);
    }

    /// <summary>
    /// The words of the files a side's entry reaches, each file once, and as often as it is read. The
    /// second can be any number: forty files that each read the next one twice are a million million.
    /// </summary>
    public static (double Once, double AsRead) Count(JoinTree tree, string entry, string root, JoinLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var files = new Dictionary<string, (int Words, List<string> Reads)>(StringComparer.Ordinal);
        var total = new Dictionary<string, double>(StringComparer.Ordinal);
        var path = new Stack<(string File, int Next)>();
        long bytes = 0;
        Enter(entry);
        while (path.TryPop(out var at))
        {
            ct.ThrowIfCancellationRequested();
            var (words, reads) = files[at.File];
            if (at.Next < reads.Count)
            {
                path.Push(at with { Next = at.Next + 1 });

                // A file that is open already reads itself by way of others; the scan says so.
                if (!files.ContainsKey(reads[at.Next]))
                {
                    Enter(reads[at.Next]);
                }

                continue;
            }

            total[at.File] = words + reads.Sum(r => total.GetValueOrDefault(r));
        }

        return (files.Values.Sum(f => (double)f.Words), total[entry]);

        void Enter(string file)
        {
            files[file] = Look(file);
            path.Push((file, 0));
        }

        (int Words, List<string> Reads) Look(string file)
        {
            // Not there, or a drawing, which is never parsed.
            if (JoinScan.IsDrawing(file) || tree.Read(file) is not { } content)
            {
                return (0, []);
            }

            bytes += content.Length;
            if (bytes > limits.SideBytes)
            {
                throw new JoinRefusal(JoinCodes.TooLarge, file);
            }

            var full = JoinScan.FullOf(root, file);
            var text = JoinScan.ReadText(full, file, content, limits, out var words).Text;
            var reads = TherionCompileCopy.FilesNamed(text)
                .Select(name => JoinReads.Resolve(name, full, tree, root))
                .OfType<string>()
                .Select(target => JoinScan.RelativeOf(root, target))
                .OfType<string>()
                .Where(tree.Has)
                .ToList();
            return (words, reads);
        }
    }
}
