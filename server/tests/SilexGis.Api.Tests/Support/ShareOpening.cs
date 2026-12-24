// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using System.Text.Json;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A full administrator's opening of a share as the administrators' tab sends it: the share's last
/// change and each file's hash, as the tab's list shows them.
/// </summary>
public static class ShareOpening
{
    public const string AdminShares = "/api/v1/admin/pipelines/shares";

    /// <summary>A body that names nothing the caller was shown, for a refusal that comes before what was seen is asked.</summary>
    public static readonly object NothingSeen = new { updatedAt = DateTimeOffset.UnixEpoch, items = Array.Empty<object>() };

    /// <summary>What the tab shows of <paramref name="shareId"/> to <paramref name="admin"/>, as the opening sends it.</summary>
    public static async Task<object> SeenAsync(HttpClient admin, Guid shareId)
    {
        var list = await admin.GetFromJsonAsync<JsonElement>(AdminShares);
        var share = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("shareId").GetGuid() == shareId).GetProperty("share");
        return Of(share);
    }

    /// <summary>The opening's body for a share as a list showed it.</summary>
    public static object Of(JsonElement share) => new
    {
        updatedAt = share.GetProperty("updatedAt").GetDateTimeOffset(),
        items = share.GetProperty("items").EnumerateArray()
            .Select(i => new { slug = i.GetProperty("slug").GetString(), sha256 = i.GetProperty("sha256").GetString() })
            .ToArray(),
    };

    /// <summary>Opens a share as the tab does, after reading the list.</summary>
    public static async Task<HttpResponseMessage> OpenAsync(HttpClient admin, Guid shareId) =>
        await admin.PostAsJsonAsync($"{AdminShares}/{shareId}/open", await SeenAsync(admin, shareId));

    /// <summary>Asks to open a share naming nothing seen.</summary>
    public static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid shareId) =>
        client.PostAsJsonAsync($"{AdminShares}/{shareId}/open", NothingSeen);
}
