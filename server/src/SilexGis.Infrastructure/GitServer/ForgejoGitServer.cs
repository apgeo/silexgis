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
public sealed partial class ForgejoGitServer(IHttpClientFactory clients, IOptions<GitServerOptions> options) : IGitServer
{
    public const string HttpClientName = "git-server";

    /// <summary>How long one call may take before the server counts as unreachable.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private volatile string? serviceToken;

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
    internal void UseServiceToken(string token) => serviceToken = token;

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

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, Credential credential, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, body, credential, ct);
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
    /// One call, under <c>/api/v1</c>. Answers the response when the server said yes; throws the typed
    /// failure otherwise, with the response's body left unread.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body, Credential credential, CancellationToken ct)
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
        response.Dispose();
        throw new GitServerException(
            status switch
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

    // A call of the other two parts that is not there yet.
    private static NotSupportedException NotYet() => new("This call to the git server is not available in this build.");

    private AuthenticationHeaderValue Authorization(Credential credential)
    {
        var token = serviceToken;
        if (credential == Credential.ServiceToken && token is not null)
        {
            return new AuthenticationHeaderValue("token", token);
        }

        var pair = Encoding.UTF8.GetBytes($"{Options.ServiceUser}:{Options.ServicePassword}");
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(pair));
    }

    private sealed record VersionAnswer(string? Version);
}
