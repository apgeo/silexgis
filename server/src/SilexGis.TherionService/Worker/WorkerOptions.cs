// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;
using SilexGis.Domain.Auth;

namespace SilexGis.TherionService.Worker;

/// <summary>
/// The build worker's own settings: whose worker it is, how it proves that, and where it works.
/// What a compile may take is set by the survey compiler's settings, which the worker reads as the
/// application does, because it runs the same code.
/// </summary>
public sealed partial class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>The address of the installation it works for, such as <c>https://caves.example.org</c>. Required.</summary>
    public string Server { get; set; } = "";

    /// <summary>A file that holds the worker's token and nothing else.</summary>
    public string TokenFile { get; set; } = "/run/secrets/silexgis_worker_token";

    /// <summary>The token itself, for a launcher that can only pass variables; the file wins where there is one.</summary>
    public string Token { get; set; } = "";

    /// <summary>
    /// Where it works. Each process makes a directory of its own under it, and in that a folder for
    /// the task it holds, so several may share one.
    /// </summary>
    public string WorkDir { get; set; } = "/work/tasks";

    /// <summary>What it announces it can do, as names with commas between them.</summary>
    public string Capabilities { get; set; } = "therion";

    /// <summary>
    /// Allows a server's address of <c>http</c> that is not on this machine. The token and every
    /// survey then travel in clear: only for a worker on the server's own internal network.
    /// </summary>
    public bool AllowInsecureServer { get; set; }

    /// <summary>A file touched whenever the server has answered, whose age a health check reads. Empty for none.</summary>
    public string AliveFile { get; set; } = "/run/worker/alive";

    /// <summary><see cref="Capabilities"/> as a list, or why it is none.</summary>
    public (IReadOnlyList<string> Names, string? Refusal) CapabilityNames()
    {
        var names = (Capabilities ?? "")
            .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return names.Count is > 0 and <= 16 && names.All(n => CapabilityPattern().IsMatch(n))
            ? (names, null)
            : ([], $"{Variable(nameof(Capabilities))} names nothing a worker can announce; it is a list such as therion.");
    }

    /// <summary>
    /// The server's address, or why it cannot be used: it must be <c>https</c>, unless the server is
    /// this machine or plain <c>http</c> was allowed.
    /// </summary>
    public (Uri? Address, string? Refusal) ServerAddress()
    {
        var variable = Variable(nameof(Server));
        if (string.IsNullOrWhiteSpace(Server))
        {
            return (null, $"No server is named: set {variable} to the installation's address, https://…");
        }

        if (!Uri.TryCreate(Server.Trim(), UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
            || address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
        {
            return (null, $"{variable} is not the address of a server: write it as https://host, with no account, query or fragment.");
        }

        if (address.Scheme == Uri.UriSchemeHttp && !address.IsLoopback && !AllowInsecureServer)
        {
            return (null,
                $"{variable} is not https and is not this machine: the token and every survey would travel in clear. "
                + $"Use https://…, or set {Variable(nameof(AllowInsecureServer))}=true on the server's own internal network.");
        }

        return (address, null);
    }

    /// <summary>Whether a token's file is there; it wins over the variable.</summary>
    public bool TokenFromFile => !string.IsNullOrWhiteSpace(TokenFile) && File.Exists(TokenFile);

    /// <summary>Whether anything was given as the token, usable or not.</summary>
    public bool HasToken => TokenFromFile || !string.IsNullOrWhiteSpace(Token);

    /// <summary>The token, or why there is none that can be used. The refusal never quotes what was read.</summary>
    public (string? Token, string? Refusal) ReadToken()
    {
        string token;
        string from;
        if (TokenFromFile)
        {
            from = $"The file {TokenFile}";
            try
            {
                using var stream = File.OpenRead(TokenFile);
                var buffer = new byte[MaxTokenFileBytes + 1];
                var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                token = read > MaxTokenFileBytes ? "" : Encoding.UTF8.GetString(buffer, 0, read).Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, $"{from}, which should hold the worker's token, cannot be read.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(Token))
        {
            from = Variable(nameof(Token));
            token = Token.Trim();
        }
        else
        {
            return (null,
                $"There is no token: put the one the worker was issued into {(string.IsNullOrWhiteSpace(TokenFile) ? "a file" : TokenFile)} "
                + $"({Variable(nameof(TokenFile))}), or set {Variable(nameof(Token))}.");
        }

        return WorkerTokens.IsPlausible(token) && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? (token, null)
            : (null, $"{from} does not hold a worker's token: one starts with {WorkerTokens.Marker} and is shown once, when it is issued.");
    }

    /// <summary>The environment variable of the setting <paramref name="name"/>.</summary>
    public static string Variable(string name) => $"SILEXGIS__{SectionName}__{name}";

    private const int MaxTokenFileBytes = 4096;

    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CapabilityPattern();
}
