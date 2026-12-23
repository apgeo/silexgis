// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// <see cref="IGitServer"/> over the installation's Forgejo, by its HTTP interface: this part holds
/// what every call shares — the client, the two credentials, and how an answer becomes a result or a
/// typed failure. The calls about accounts and tokens and those about repositories are in the two
/// other parts of the class.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two credentials.</b> The service account's password, by Basic authentication, for the
/// administration routes and for making a token in a person's account — the routes that ask for it.
/// The service account's own token, which it makes for itself at start and which lives only in
/// memory, for the routine calls about repositories. The password reaches no git process.
/// </para>
/// <para>
/// <b>No redirect is followed.</b> A renamed account's old name answers with a redirect to the new
/// one; following it would be trusting a name. A redirect is a refusal with its status.
/// </para>
/// <para>
/// <b>No answer's words leave this class.</b> A body may quote a name, so a failure carries its kind
/// and status only.
/// </para>
/// </remarks>
public sealed partial class ForgejoGitServer(
    IHttpClientFactory clients, IOptions<GitServerOptions> options, GitServiceSession? session = null) : IGitServer
{
    public const string HttpClientName = "git-server";

    /// <summary>How long one call may take before the server counts as unreachable.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly GitServiceSession session = session ?? new GitServiceSession();

    private GitServerOptions Options => options.Value;

    /// <summary>Which of the two credentials a call is made with.</summary>
    private enum Credential
    {
        /// <summary>The service account's password: administration, and tokens in other accounts.</summary>
        Password,

        /// <summary>The service account's own token, or its password while it has none yet.</summary>
        ServiceToken,
    }

    /// <summary>The service account's own token, made at start; kept in memory only.</summary>
    internal void UseServiceToken(string token) => session.Use(token);

    public async Task<GitServerInfo> InfoAsync(CancellationToken ct)
    {
        try
        {
            var version = await GetAsync<VersionAnswer>("version", Credential.Password, ct);
            return new GitServerInfo(true, version.Version);
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.Unreachable)
        {
            return new GitServerInfo(false, null);
        }
    }

    private Task<T> GetAsync<T>(string path, Credential credential, CancellationToken ct) =>
        SendAsync<T>(HttpMethod.Get, path, body: null, credential, ct);

    private async Task<T> SendAsync<T>(
        HttpMethod method, string path, object? body, Credential credential, CancellationToken ct, Refusal? refusal = null)
    {
        using var response = await SendAsync(method, path, body, credential, ct, refusal);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                ?? throw new GitServerException(GitServerFailure.Refused, (int)response.StatusCode);
        }
        catch (JsonException)
        {
            throw new GitServerException(GitServerFailure.Refused, (int)response.StatusCode);
        }
    }

    /// <summary>
    /// Reads a refusal's words inside this class to tell apart answers the server gives one status
    /// for — a name taken from a name refused — and answers the failure it means, or null for the
    /// status's own. The words go no further than this.
    /// </summary>
    private delegate GitServerFailure? Refusal(HttpStatusCode status, string words);

    /// <summary>
    /// One call, under <c>/api/v1</c>. Answers the response when the server said yes; throws the typed
    /// failure otherwise, with the response's body left unread unless <paramref name="refusal"/> asks
    /// to read it.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body, Credential credential, CancellationToken ct, Refusal? refusal = null)
    {
        using var request = new HttpRequestMessage(method, "api/v1/" + path);
        request.Headers.Authorization = Authorization(credential);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CallTimeout);
        HttpResponseMessage response;
        try
        {
            response = await Client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (HttpRequestException)
        {
            throw new GitServerException(GitServerFailure.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GitServerException(GitServerFailure.Unreachable);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        GitServerFailure? named = null;
        if (refusal is not null)
        {
            named = refusal(status, await WordsAsync(response, ct));
        }

        response.Dispose();
        if (status == HttpStatusCode.Unauthorized && credential == Credential.ServiceToken && session.Token is not null)
        {
            // The token was deleted on the server — a restore of an older volume, an operator's
            // hand — so the next start of a run makes a new one rather than failing until a restart.
            session.Forget();
        }

        throw new GitServerException(
            named ?? status switch
            {
                HttpStatusCode.Unauthorized => GitServerFailure.Unauthorized,
                HttpStatusCode.NotFound => GitServerFailure.NotFound,
                HttpStatusCode.Conflict => GitServerFailure.Conflict,
                HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                    => GitServerFailure.Unreachable,
                _ => GitServerFailure.Refused,
            },
            (int)status);
    }

    private HttpClient Client() => clients.CreateClient(HttpClientName);

    // A refusal's words, at most a few kilobytes of them, read only to tell two refusals apart.
    private static async Task<string> WordsAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            return text.Length > 4096 ? text[..4096] : text;
        }
        catch (HttpRequestException)
        {
            return string.Empty;
        }
    }

    /// <summary>Every page of a list the server answers fifty at a time.</summary>
    private async Task<List<T>> PagesAsync<T>(string path, Credential credential, CancellationToken ct)
    {
        var all = new List<T>();
        var separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        for (var page = 1; page <= MaxPages; page++)
        {
            var batch = await GetAsync<List<T>>($"{path}{separator}limit={PageSize}&page={page}", credential, ct);
            all.AddRange(batch);
            if (batch.Count < PageSize)
            {
                return all;
            }
        }

        // A list longer than this is no server of SilexGIS's own: refused rather than read in part,
        // since a part read as the whole would let what is beyond it stand.
        throw new GitServerException(GitServerFailure.Refused);
    }

    private const int PageSize = 50;

    private const int MaxPages = 400;

    private static string Segment(string value) => Uri.EscapeDataString(value);

    private AuthenticationHeaderValue Authorization(Credential credential)
    {
        var token = session.Token;
        if (credential == Credential.ServiceToken && token is not null)
        {
            return new AuthenticationHeaderValue("token", token);
        }

        var pair = Encoding.UTF8.GetBytes($"{Options.ServiceUser}:{Options.ServicePassword}");
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(pair));
    }

    private sealed record VersionAnswer(string? Version);
}
