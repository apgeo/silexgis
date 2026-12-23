// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Settings;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>A repository as git is to reach it.</summary>
/// <param name="Url">Its address.</param>
/// <param name="Branch">The branch read.</param>
/// <param name="Username">The user name sent with the token, or null for a placeholder.</param>
/// <param name="Token">The read token, or null for none.</param>
/// <remarks>
/// A source is <see cref="Trusted"/> only when the installation itself made it for its own git
/// server, which is reached over http on the server's own network. Nothing a request or a row holds
/// can make one: the mark has no public setter and is no parameter, and it holds only for the
/// address it was made for, so a copy pointed elsewhere is an ordinary source again.
/// </remarks>
public sealed record GitSource(string Url, string Branch, string? Username, string? Token)
{
    private string? trustedFor;

    /// <summary>Whether this is a source of the installation's own git server: allowed http, and its own network.</summary>
    public bool Trusted => trustedFor is not null && string.Equals(trustedFor, Url, StringComparison.Ordinal);

    /// <summary>A source of the installation's own git server; made only where hosted repositories are reached.</summary>
    internal static GitSource MadeTrusted(string url, string branch, string? username, string? token) =>
        new(url, branch, username, token) { trustedFor = url };
}

/// <summary>Why git could not do what it was asked, as a stable code and a sentence for the reader.</summary>
public sealed class PipelineGitException(string code, string message) : Exception(message)
{
    /// <summary>A look or a build that failed for a reason of the server's own; its log has it.</summary>
    public const string UnexpectedCode = "pipeline.unexpected";

    public string Code { get; } = code;
}

/// <summary>
/// Reads a branch's head and one commit's files from a git repository, through the git program.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is checked out. A commit is fetched into an empty bare repository of its own and the
/// files of its tree are written out by <c>git archive</c> as a tar stream, so no working tree, hook,
/// attribute filter or submodule of the repository ever runs or is written to disk here; what the
/// stream holds is unpacked later, by code that refuses links and bounds the size.
/// </para>
/// <para>
/// git runs with no configuration but what is given here: no system or user files, no prompts,
/// and only the protocols the installation allows — <c>https</c>, plus <c>file</c> where local
/// repositories are allowed. The token travels in the environment as an authorization header,
/// never in the address or the argument list, where any process listing would show it.
/// </para>
/// </remarks>
public sealed partial class GitRemote(IOptions<PipelineOptions> options, ILogger<GitRemote> logger)
{
    public const string AuthCode = "pipeline.git_auth";
    public const string NotFoundCode = "pipeline.git_not_found";
    public const string UnreachableCode = "pipeline.git_unreachable";
    public const string BranchMissingCode = "pipeline.branch_missing";
    public const string TimeoutCode = "pipeline.git_timeout";
    public const string TooLargeCode = "pipeline.repository_too_large";
    public const string FailedCode = "pipeline.git_failed";
    public const string UnavailableCode = "pipeline.git_unavailable";
    public const string PrivateAddressCode = "pipeline.private_address";

    private const int MaxErrorBytes = 64 * 1024;

    /// <summary>How a host's name is turned into the addresses that are checked; the system's resolver but in tests.</summary>
    internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = Dns.GetHostAddressesAsync;

    /// <summary>The placeholder user name sent with a token when the project names none; hosts that read only the token accept any.</summary>
    public const string PlaceholderUsername = "silexgis";

    /// <summary>Whether an address is one this installation lets a project name.</summary>
    public static bool AllowedUrl(string? url, bool allowLocal)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2000 || url.Any(char.IsControl) || url.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        // A user name or password in the address would be stored and shown as part of it.
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        // Matched on the text as well as the parsed scheme: a bare path parses as a file address
        // on Linux, and the address is kept and shown as written, so only the explicit form is taken.
        return uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0 && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || allowLocal && uri.Scheme == Uri.UriSchemeFile && url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a branch name is one git accepts and that cannot be read as an option.</summary>
    public static bool AllowedBranch(string? branch) =>
        !string.IsNullOrEmpty(branch) && branch.Length <= 200 && BranchPattern().IsMatch(branch)
        && !branch.Contains("..", StringComparison.Ordinal) && !branch.Contains("//", StringComparison.Ordinal)
        && !branch.EndsWith('/') && !branch.EndsWith(".lock", StringComparison.Ordinal);

    /// <summary>The full ref of a branch.</summary>
    public static string RefOf(string branch) => "refs/heads/" + branch;

    /// <summary>The commit at the head of the source's branch.</summary>
    public async Task<string> HeadAsync(GitSource source, string workRoot, CancellationToken ct)
    {
        var pin = await CheckAddressAsync(source, ct);
        var home = NewDirectory(workRoot);
        try
        {
            var output = new StringBuilder();
            await RunAsync(["ls-remote", "--heads", source.Url, RefOf(source.Branch)], source, home, null, output, ct, pin: pin);
            foreach (var line in output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length == 2 && parts[1].Trim() == RefOf(source.Branch) && CommitPattern().IsMatch(parts[0]))
                {
                    return parts[0];
                }
            }

            throw new PipelineGitException(BranchMissingCode, $"The repository has no branch '{source.Branch}'.");
        }
        finally
        {
            Delete(home);
        }
    }

    /// <summary>
    /// Fetches the head of the source's branch and writes its files to <paramref name="destination"/>
    /// as a tar stream. Answers the commit written, which is the head when it was fetched and may
    /// be later than the one the branch was last seen at.
    /// </summary>
    public async Task<string> ArchiveAsync(GitSource source, string workRoot, Stream destination, CancellationToken ct)
    {
        var settings = options.Value;
        var pin = await CheckAddressAsync(source, ct);
        var home = NewDirectory(workRoot);
        try
        {
            var repository = Path.Combine(home, "repository.git");
            await RunAsync(["init", "--bare", "--quiet", repository], source, home, null, null, ct);
            await RunAsync(
                ["-C", repository, "fetch", "--quiet", "--depth", "1", "--no-tags", "--no-recurse-submodules", source.Url, RefOf(source.Branch)],
                source, home, null, null, ct, watch: repository, pin: pin);

            // A shallow fetch of one commit is about the size of its files, compressed; a
            // repository whose fetch is already past the bound is refused before it is unpacked.
            if (SizeOf(repository) > settings.MaxRepositoryBytes)
            {
                throw TooLarge(settings.MaxRepositoryBytes);
            }

            var commit = new StringBuilder();
            await RunAsync(["-C", repository, "rev-parse", "--verify", "FETCH_HEAD^{commit}"], source, home, null, commit, ct);
            var sha = commit.ToString().Trim();
            if (!CommitPattern().IsMatch(sha))
            {
                throw new PipelineGitException(FailedCode, "git did not say which commit it fetched.");
            }

            // The commit's tree is archived, not the commit: for a commit git fills the placeholders
            // of files marked export-subst in the repository's attributes with the commit's own
            // details — its id, committer, date — so two commits holding the same files would
            // build different content. A tree's archive carries no commit header and would stamp
            // its entries with the time of day, so they are stamped with the commit's time here,
            // which is what a build takes as its epoch.
            var committed = new StringBuilder();
            await RunAsync(["-C", repository, "show", "-s", "--format=%ct", sha], source, home, null, committed, ct);
            if (!long.TryParse(committed.ToString().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            {
                throw new PipelineGitException(FailedCode, "git did not say when the commit was made.");
            }

            await RunAsync(
                ["-C", repository, "archive", "--format=tar", "--mtime=@" + seconds.ToString(CultureInfo.InvariantCulture), sha + "^{tree}"],
                source, home, destination, null, ct);
            return sha;
        }
        finally
        {
            Delete(home);
        }
    }

    private static PipelineGitException TooLarge(long max) =>
        new(TooLargeCode, $"The repository is larger than this server builds ({max / (1024 * 1024)} MB).");

    /// <param name="watch">A directory git writes into whose size is kept under the repository bound while it runs.</param>
    /// <param name="pin">The addresses git is to connect to for the address's host, as the check found them; null to let it resolve.</param>
    private async Task RunAsync(
        IReadOnlyList<string> arguments, GitSource source, string home, Stream? stdout, StringBuilder? text, CancellationToken ct,
        string? watch = null, string? pin = null)
    {
        var settings = options.Value;
        var info = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = home,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("protocol.version=2");
        // A redirect could carry the request to a host the address does not name, one on this
        // server's own network included.
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("http.followRedirects=false");
        // The host is resolved once, by the check, and git connects to what the check saw: asked
        // again, a name may answer an address on this server's own network.
        if (pin is not null)
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("http.curloptResolve=" + pin);
        }

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        // Nothing of this machine's or this account's git configuration applies, and git never
        // waits for somebody to type a password.
        info.Environment.Clear();
        info.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "";
        info.Environment["HOME"] = home;
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = EmptyFile(home);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_ASKPASS"] = "";
        info.Environment["SSH_ASKPASS"] = "";
        info.Environment["GIT_ALLOW_PROTOCOL"] = source.Trusted ? "http:https" : settings.AllowLocalRepositories ? "https:file" : "https";
        if (!string.IsNullOrEmpty(source.Token))
        {
            var pair = $"{(string.IsNullOrWhiteSpace(source.Username) ? PlaceholderUsername : source.Username)}:{source.Token}";
            info.Environment["GIT_CONFIG_COUNT"] = "1";
            info.Environment["GIT_CONFIG_KEY_0"] = "http.extraHeader";
            info.Environment["GIT_CONFIG_VALUE_0"] = "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.GitTimeout);

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new PipelineGitException(UnavailableCode, "This server cannot run git.");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new PipelineGitException(UnavailableCode, "This server cannot run git.");
        }

        using (process)
        {
            process.StandardInput.Close();
            var errors = ReadBoundedAsync(process.StandardError.BaseStream, MaxErrorBytes, timeout.Token);
            var tooLarge = false;
            using var watching = watch is null ? null : WatchSize(watch, settings.MaxRepositoryBytes, () =>
            {
                tooLarge = true;
                Kill(process);
            });
            try
            {
                if (stdout is not null)
                {
                    tooLarge = !await CopyBoundedAsync(process.StandardOutput.BaseStream, stdout, settings.MaxRepositoryBytes * 2, timeout.Token);
                }
                else
                {
                    var read = await ReadBoundedAsync(process.StandardOutput.BaseStream, MaxErrorBytes, timeout.Token);
                    text?.Append(read);
                }

                if (tooLarge)
                {
                    Kill(process);
                }

                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                throw new PipelineGitException(TimeoutCode, $"git did not finish within {settings.GitTimeout.TotalMinutes:0.#} minutes and was stopped.");
            }

            if (tooLarge)
            {
                throw TooLarge(settings.MaxRepositoryBytes);
            }

            var said = await errors;
            if (process.ExitCode != 0)
            {
                // What git said can name the address and the host's own words; it goes to the
                // operator's log, and the reader gets the kind of failure.
                logger.LogInformation("git {Command} exited {Exit}: {Error}", arguments[0] == "-C" ? arguments[2] : arguments[0], process.ExitCode, said);
                throw Classify(said, source);
            }
        }
    }

    internal static PipelineGitException Classify(string said, GitSource source)
    {
        // The installation's own git server answers a sign-in it forbids with a page that is no
        // repository, and git says it could not tell the hash algorithm. From an address somebody
        // typed that means nothing in particular; from the server SilexGIS runs, the one account it
        // reads with is refused — the credential, not the repository.
        if (source.Trusted && said.Contains("could not determine hash algorithm", StringComparison.OrdinalIgnoreCase))
        {
            return new PipelineGitException(AuthCode, "The installation's own git server refused SilexGIS's sign-in.");
        }

        if (said.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase)
            || said.Contains("could not read Username", StringComparison.OrdinalIgnoreCase)
            || said.Contains("403", StringComparison.Ordinal) || said.Contains("401", StringComparison.Ordinal))
        {
            return new PipelineGitException(AuthCode, "The repository refused the token, or needs one.");
        }

        if (said.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || said.Contains("does not appear to be a git repository", StringComparison.OrdinalIgnoreCase)
            || said.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
        {
            return new PipelineGitException(NotFoundCode, "There is no repository at that address, or the token may not read it.");
        }

        if (said.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase))
        {
            return new PipelineGitException(BranchMissingCode, $"The repository has no branch '{source.Branch}'.");
        }

        if (said.Contains("Could not resolve host", StringComparison.OrdinalIgnoreCase)
            || said.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase)
            || said.Contains("unable to access", StringComparison.OrdinalIgnoreCase))
        {
            return new PipelineGitException(UnreachableCode, "The repository's server could not be reached.");
        }

        if (said.Contains("transport", StringComparison.OrdinalIgnoreCase) && said.Contains("not allowed", StringComparison.OrdinalIgnoreCase))
        {
            return new PipelineGitException(NotFoundCode, "This server does not read repositories at addresses of that kind.");
        }

        return new PipelineGitException(FailedCode, "git could not read the repository; the server's log has what it said.");
    }

    private static async Task<string> ReadBoundedAsync(Stream stream, int max, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var kept = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (kept.Length < max)
            {
                kept.Write(buffer, 0, (int)Math.Min(read, max - kept.Length));
            }
        }

        return Encoding.UTF8.GetString(kept.ToArray());
    }

    /// <summary>Copies at most <paramref name="max"/> bytes; false when there was more.</summary>
    private static async Task<bool> CopyBoundedAsync(Stream source, Stream destination, long max, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > max)
            {
                return false;
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        return true;
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string NewDirectory(string workRoot)
    {
        var path = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string EmptyFile(string home)
    {
        var path = Path.Combine(home, "empty.gitconfig");
        if (!File.Exists(path))
        {
            File.WriteAllText(path, string.Empty);
        }

        return path;
    }

    /// <summary>
    /// Checks a directory's size every second and calls <paramref name="over"/> once when it is
    /// past <paramref name="max"/>; disposing stops it.
    /// </summary>
    private static Timer WatchSize(string directory, long max, Action over)
    {
        var fired = 0;
        return new Timer(
            _ =>
            {
                try
                {
                    if (Volatile.Read(ref fired) == 0 && Directory.Exists(directory) && SizeOf(directory) > max
                        && Interlocked.Exchange(ref fired, 1) == 0)
                    {
                        over();
                    }
                }
                catch (IOException)
                {
                    // A file git removed while it was being counted; the next tick counts again.
                }
            },
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Holds a source to what the installation lets a build reach, before git runs. An address
    /// somebody typed must be one the installation accepts — https, or a local path where those are
    /// allowed — and an https address whose host is, or resolves to, an address of this server's own
    /// networks — loopback, private, link-local, shared (carrier-grade and tailnet), multicast, or one
    /// that carries such an address inside it — is refused unless the installation allows them.
    /// Answers how git is to connect: to exactly the addresses checked, so that a name answering
    /// differently when git asks again reaches nothing the check did not see. A trusted source is the
    /// installation's own git server and is not held to any of this.
    /// </summary>
    private async Task<string?> CheckAddressAsync(GitSource source, CancellationToken ct)
    {
        if (source.Trusted)
        {
            return null;
        }

        var settings = options.Value;
        if (!AllowedUrl(source.Url, settings.AllowLocalRepositories))
        {
            // Answered as git answers a transport it is not allowed, which this would otherwise reach.
            throw new PipelineGitException(NotFoundCode, "This server does not read repositories at addresses of that kind.");
        }

        var uri = new Uri(source.Url);
        if (settings.AllowPrivateAddresses || uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        IPAddress[] addresses;
        if (IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await Resolve(uri.IdnHost, ct);
            }
            catch (SocketException)
            {
                // A name that does not resolve is git's to report, as unreachable.
                return null;
            }
        }

        if (addresses.Any(Internal))
        {
            throw new PipelineGitException(PrivateAddressCode, "The repository's address is on this server's own network, which builds do not reach.");
        }

        if (literal is not null || addresses.Length == 0)
        {
            return null;
        }

        var listed = string.Join(',', addresses.Select(a => a.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{a}]" : a.ToString()));
        return string.Create(CultureInfo.InvariantCulture, $"{uri.IdnHost}:{uri.Port}:{listed}");
    }

    /// <summary>
    /// Whether an address belongs to a network a server's neighbours sit on rather than the internet:
    /// the one rule every call this server makes outward is held to.
    /// </summary>
    public static bool Internal(IPAddress address) => MessagingEndpointRules.IsInternal(address);

    private static long SizeOf(string directory) =>
        new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    private void Delete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "A git work directory could not be deleted: {Directory}", directory);
        }
    }

    [GeneratedRegex("^[0-9a-f]{40}([0-9a-f]{24})?\\z")]
    private static partial Regex CommitPattern();

    // What git's own check accepts, narrowed: no leading dash or dot, no spaces, no control
    // characters and none of ~ ^ : ? * [ \ or @{.
    [GeneratedRegex(@"^(?![-.])(?!.*@\{)[A-Za-z0-9._/+\-]+\z")]
    private static partial Regex BranchPattern();
}
