// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// The set of routes a caller with no credentials at all may reach, pinned as a whole.
/// </summary>
/// <remarks>
/// <para>
/// Everything under the versioned API refuses an unauthenticated caller by default, and each
/// exception is a deliberate act with a reason. Until this test existed the record of which
/// exceptions had been made was prose in a document, kept by hand, and by the time it was checked
/// it was missing four routes that had been live for months — because nothing anywhere compared
/// the two. So the comparison is made here, against the application's own routing table, and it
/// is an equality rather than a subset: a route that joins the anonymous surface fails this test
/// the day it is added, and so does one that quietly leaves it.
/// </para>
/// <para>
/// Scoped to the versioned API because that is the surface with a default to be an exception to.
/// The protocol endpoints, the health probes and the served description sit outside it and were
/// never inside the default-deny group, so listing them here would suggest they are exceptions to
/// a rule that does not reach them.
/// </para>
/// <para>
/// Read from the endpoint metadata rather than from the source, because that is the same place
/// the served description reads it from when it decides which operations to publish as needing no
/// token — so the two records cannot disagree about what the surface is.
/// </para>
/// <para>
/// Matched on the method as well as the pattern, and on the pattern exactly as the router keeps
/// it — route constraints included — so that renaming a route or widening the methods it answers
/// fails here rather than silently matching something else.
/// </para>
/// </remarks>
public sealed class AnonymousSurfaceTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory = new(postgres.ConnectionString);

    /// <summary>
    /// Every route under the versioned API that answers a caller carrying nothing, and why each
    /// one is allowed to. A line added here without a reason to say is a line that should not be
    /// added.
    /// </summary>
    internal static readonly (string Method, string Route, string Why)[] Recorded =
    [
        // Signing in cannot require being signed in.
        ("POST", "/api/v1/auth/login", "the caller has no session yet, which is the point"),
        ("POST", "/api/v1/auth/logout", "ending a session that may already be gone"),
        ("POST", "/api/v1/auth/register", "creating the account, where the installation allows it"),
        ("POST", "/api/v1/auth/password/forgot", "asked precisely by somebody who cannot sign in"),
        ("POST", "/api/v1/auth/password/reset", "the emailed token is the whole claim"),
        ("POST", "/api/v1/auth/email/confirm", "the emailed token is the whole claim"),
        ("POST", "/api/v1/auth/email/resend", "the confirmation has not happened yet"),
        ("POST", "/api/v1/auth/2fa/send", "sent in the middle of signing in, before there is a session"),
        ("POST", "/api/v1/auth/2fa/verify", "finishes a sign-in held at its second factor, before there is a session"),
        ("GET", "/api/v1/auth/config", "which sign-in methods to offer, needed to draw the sign-in page"),
        ("GET", "/api/v1/auth/external/{provider}", "begins a sign-in at an external provider"),
        ("GET", "/api/v1/auth/external/{provider}/callback", "the provider returns here, carrying its own proof"),

        // The application's own identity, which it is required to state.
        ("GET", "/api/v1/about", "name, version, licence and where the source is, which the licence requires be reachable"),

        // A token in the address is the credential, because the caller cannot send a header.
        ("GET", "/api/v1/files/{id:guid}/content", "loaded ambiently by the browser, which cannot attach a token header"),
        ("GET", "/api/v1/files/{id:guid}/thumbnail", "loaded ambiently by the browser, which cannot attach a token header"),
        ("GET", "/api/v1/files/{id:guid}/pages/{page:int}/render", "loaded ambiently by the browser, which cannot attach a token header"),
        ("GET", "/api/v1/files/{id:guid}/pages/{page:int}/text", "answers on the same terms as the picture of the same page"),
        ("GET", "/api/v1/photo-libraries/{source}/thumbnails/{reference}", "a picture in a neighbouring photo library, loaded ambiently by the browser; the token carries the decision made where the layer was served"),
        ("GET", "/api/v1/terrain/derivatives/{id:guid}/rasters/{rasterId:long}/content", "a computed picture of the ground, read in ranges by a tile reader that can attach no header; the token carries the terrain-right decision made when the listing was served"),
        ("GET", "/api/v1/cave-potential/results/{id:guid}/content", "the map of one cave-potential run, read in ranges by a tile reader that can attach no header; the token lasts minutes and is minted only when the result is listed to a reader who has just passed its reading rule"),
        ("GET", "/api/v1/terrain/flow/results/{id:guid}/content/{product}", "one picture of one water-flow run, read in ranges by a tile reader that can attach no header; the token lasts minutes and is minted only when the run is listed to a reader who may read the terrain and place the area it was run over"),
        ("GET", "/api/v1/survey-models/{id:guid}/tiles/{**path}", "one entry of a scan's tileset archive, fetched by a tile reader that can attach no header and derives every tile's address from the root it was handed; the token is a file delivery token over the archive, minted when the scan was listed to a caller who may see it, and the tiles carry no coordinates"),

        // A token somebody was handed deliberately is the credential.
        ("POST", "/api/v1/notifications/unsubscribe", "the signed token in the message is the claim; stopping mail cannot need an account"),
        ("GET", "/api/v1/shared/features/{token}", "a link somebody chose to hand out; the token is the credential"),
        ("GET", "/api/v1/shared/views/{token:guid}", "a link somebody chose to hand out; the token is the credential"),
        ("GET", "/api/v1/shared/views/{token:guid}/cave-entrances", "the same link's map data, only while it is a link and only if the view had the overlay on: entrances of caves that are themselves public, only inside the view's own reach and narrowed by its tag filter, as nobody in particular — a protected cave left off entirely, neither drawn nor counted, no identifiers — through the same cluster and point statements the workspace map uses; switched off by SILEXGIS__Map__SharedViewData"),
        ("GET", "/api/v1/shared/views/{token:guid}/features", "the same link's surface features on the same terms: rows that are themselves public, inside the view's reach, every protected feature left off, no identifiers"),
        ("GET", "/api/v1/public/albums/{token}", "a link somebody chose to hand out; the token is the credential"),
        ("GET", "/api/v1/public/survey-uploads/{token}", "a link to one survey upload's results that its uploader asked for, or its account's preference made; the token is the credential, minting one takes Write and the right to share the cave, and a cave with location protection is refused a link unless the person making it acknowledged, explicitly and for that link, that the results show where the cave's passages are — recorded on the link, who and when — rather than given a page with less in it. It answers the survey's title, the cave's name only, the run's progress, the produced files' short-lived delivery addresses and the compiler's log (its tail, and the address of the whole one) — never the uploaded archive or sources, the party, the cave's id or a coordinate of its own. The log is the compiler's words over the survey and can name stations and repeat its fixed point; it is shown because the holder of the link already has the compiled model, which places every station. Protection and the installation's switch are re-decided on every read: a cave protected after an ordinary link was made, a withdrawn link, a switched-off installation and an invented token all get the one 404, save for a delivery address already handed out, which lives out its own short lifetime. A link made for the organization answers an anonymous caller 401 asking it to sign in, and any signed-in account of the installation the page — but only after everything else said the link opens, so the 401 tells nothing about a token that would not; a personal access key never counts as signed in here"),
        ("GET", "/api/v1/public/survey-uploads/{token}/log", "the same link's compiler's log, whole, as a file to save — after a compile that failed, where it says why, as after one that worked. It is the page's own answer in another form, so it is decided exactly as the page is, on every read and by the same code: a withdrawn or invented token, a cave protected since an ordinary link was made and a switched-off installation get the page's one 404, and a link made for the organization the page's 401 for a caller who has not signed in. A link that opens on an upload with no log answers a 404 of its own, given only after the link has opened"),
        ("GET", "/api/v1/public/survey-uploads/{token}/figures", "the same link's figures out of the compiler's log, whole — lengths, ranges with the stations at their ends and their absolute heights and grid positions, counts, loop closures with their stations, the coordinate system and declinations — whether the run placed the survey, and the upload's own survey measured (shape, network, orientation, depth profile) over the legs its own model was read into. What the upload's own files state, which the link already hands out as the compiled model and the log; never anything of the cave's record, its other surveys or another cave. Decided exactly as the page is, on every read and by the same code (the page's one 404 for a withdrawn or invented token, a cave protected since an ordinary link was made or a switched-off installation; its 401 for an organization link read without signing in)"),
        ("GET", "/api/v1/public/survey-uploads/{token}/geodata", "the same link's survey line work in WGS 84 as GeoJSON, KML or GPX, for the page's map and its downloads: the line the upload's own model was read into, placed by the coordinate system its own files declare — what the compiled model the link already hands out places, never the cave's stored entrance or any line of the cave's record. Decided exactly as the page is, on every read and by the same code, before the format is judged (the page's one 404, its 401 for an organization link read without signing in); 404 survey_upload.not_georeferenced when the run placed no line, 400 for a format it does not offer"),
        ("GET", "/api/v1/public/builds/{token}", "a public share of a linked repository's published files, made by somebody who holds Publish on the link by a rule and may share every cave it is bound to, with both acknowledgements ticked, and opened only by a full administrator's second act; the token is the credential (rate limit public-build-share). Off unless the operator switches public sharing on. Re-decided on every read by the share gate: every cave the repository is bound to now, the caves the share was confirmed for and the caves each served file's publication was held to must exist, and the first two be the same caves; each must carry no location protection, by its own mark or an ancestor's, or be named by a confirmation given for this share by a person who, asked again on every read, still reads that cave, sees exactly where it is and may share it — the repository must not publish every build by itself, and a file written into a document, model or sheet of the cave is served only while that thing still holds it. Answers titles, text, the caves' names and each file's name, size, hash, release number and date, and for a share fixed to one version whether a newer one exists — no id of anything, no commit, branch, address, person or coordinate. Every refusal, the switch off included, is one 404 with one body"),
        ("GET", "/api/v1/public/builds/{token}/files/{slug}", "one file of the same share, as an attachment of bytes tagged by its hash, ranges honoured (rate limit public-build-share-file, counted apart from the page, and at most a set number of files written at once for the whole installation). It calls the share gate itself on every request, range requests included, and answers the page's one 404 for every refusal; no delivery address that outlives a withdrawal is handed out, and the commit is not named"),
        ("GET", "/api/v1/public/builds/{token}/archive", "every file of the same share as one zip, streamed (rate limit public-build-share-file, and one of the same places of files written at once). It calls the share gate itself, again before each file it writes, and answers the page's one 404 for every refusal — also for a share that offers no zip: of one file, or over the server's size limit. A file shared no longer is left out and named by its label or its slug, with no reason"),
        ("GET", "/api/v1/public/trips/{token}", "a link somebody chose to hand out so a party underground can be followed; the token is the credential, minting one takes the right to share the trip's cave and to read every cave the page shows, and a cave with protected coordinates is refused publication outright rather than published with less in it — re-decided on every read, along with whether the link is still a link at all (revoked, lapsed, or its watch closed, all answering as an unknown token does), save for a delivery URL already handed out, which lives out its own short lifetime"),
        ("GET", "/api/v1/public/trips/{token}/past", "the same link asked what else this one cave has been followed on: trips of it that were published and are now over, by title, dates, a headcount and a \"there is something to play\" bit — naming nobody and carrying no position. A trip nobody published, one whose links were all revoked, and one still being followed are all absent. The link opens this on a second, longer window than the live page's, deliberately, so that a club's history stays readable after tonight's party is out; outside both windows it answers exactly what an invented token answers, so nothing here says a token was once real"),
        ("GET", "/api/v1/public/trips/{token}/past/{tripLogId:guid}", "one of those past trips played back — the party by their place in it, their teams, and where each was reported over time, drawn on the survey that trip's own reports were measured in. The cave's protection refusal, the per-participant caption and the per-row anchor are all re-decided on every read; the trip must belong to this link's cave and must no longer be live; and every refusal is the one 404 an unknown token gets"),
        ("GET", "/api/v1/calendar/feed/{token}.ics", "an account's own calendar, polled by a calendar application that can attach no header; the first token here that resolves to a person rather than to one named thing — the account's grants are assembled on every poll and never stored with the token, the rows are only the ones the account is on, each says its title, its days and a link back and nothing else, and every refusal — unknown, revoked, locked account, feeds switched off — is the one 404"),
        ("GET", "/api/v1/public/trips/{token}/live", "the same link asked who is in this one cave right now: every trip of it being followed at this moment, each with its party — the answer the archive route beside it deliberately refuses, because a share token names one trip and a club running two parties into one cave could show neither beside the other. It names a trip, its dates, its watch's state and the party as the followed page names them, and carries no cave, survey or caver identity. Each party is placed against THIS link's survey rather than its own trip's, so a report measured on a different one comes back placeless and says so — a reader is never handed a station from one survey to draw on another. It opens on the same combined window the archive does, which is what lets a page whose own trip has closed still show the parties still underground; the consequence, that an old link reports current parties for as long as its trip stays readable as past, is bounded by the archive's retention setting. Every refusal is the one 404 an invented token gets"),

        // A machine, not a person: a render node's token is the credential, checked on every call.
        ("POST", "/api/v1/render-nodes/claim", "a render node's protocol: a machine the operator runs a render worker on, which carries no account and is admitted by the node token an administrator issued; every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — asks for a render job and records that the node called"),
        ("GET", "/api/v1/render-nodes/jobs/{jobId}/bundle", "a render node's protocol: a machine the operator runs a render worker on, which carries no account and is admitted by the node token an administrator issued; every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — the stored bundle of a job this node holds on its current lease, and of no other; the bundle was made for and recorded against the account that asked for the render"),
        ("POST", "/api/v1/render-nodes/jobs/{jobId}/heartbeat", "a render node's protocol: a machine the operator runs a render worker on, which carries no account and is admitted by the node token an administrator issued; every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — progress of a job this node holds; answers continue or cancel"),
        ("PUT", "/api/v1/render-nodes/jobs/{jobId}/files/{name}", "a render node's protocol: a machine the operator runs a render worker on, which carries no account and is admitted by the node token an administrator issued; every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — one result file of a job this node holds, checked against its SHA-256"),
        ("POST", "/api/v1/render-nodes/jobs/{jobId}/complete", "a render node's protocol: a machine the operator runs a render worker on, which carries no account and is admitted by the node token an administrator issued; every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — ends a job this node holds with the files it uploaded"),
        ("POST", "/api/v1/render-nodes/jobs/{jobId}/fail", "a render node's protocol: a machine the operator runs a render worker on, which carries no account and is admitted by the node token an administrator issued; every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — ends or puts back a job this node holds"),

        ("POST", "/api/v1/pipeline-workers/hello", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — the machine says what it can run, which is kept on its record, and is told what of that it can be offered at all and why not, in words about itself: never a cave, an account, a repository, or that something waits"),
        ("POST", "/api/v1/pipeline-workers/claim", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — hands the machine one step of a build that the account answering for it could download itself, a protected cave's only to a machine let have those, or says there is none, and never that something was kept from it"),
        ("GET", "/api/v1/pipeline-workers/waiting", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — how many steps wait that the machine could be handed now, and no more about them"),
        ("GET", "/api/v1/pipeline-workers/tasks/{taskId:guid}/inputs/{sha256}", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — one file the step reads: whether the machine may have the build is asked again at every request, and each is put on record under every cave of the build before a byte goes; the task must be this worker's, under the secret its claim was answered with"),
        ("POST", "/api/v1/pipeline-workers/tasks/{taskId:guid}/heartbeat", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — keeps the task the machine's, takes the step's log, and may answer that the build was stopped; the task must be this worker's, under the secret its claim was answered with"),
        ("PUT", "/api/v1/pipeline-workers/tasks/{taskId:guid}/outputs", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — one file the step wrote, within what the step may write, read as a hostile file like any step's; the task must be this worker's, under the secret its claim was answered with"),
        ("POST", "/api/v1/pipeline-workers/tasks/{taskId:guid}/complete", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — says how the step ended; the task must be this worker's, under the secret its claim was answered with"),
        ("POST", "/api/v1/pipeline-workers/tasks/{taskId:guid}/fail", "a build worker's protocol: a machine somebody runs the worker program on, which carries no account and is admitted by the worker token an administrator issued; with workers switched off, as they are unless configured, every call is the one 404, and with them on every call without a token the server holds, not withdrawn, is the one 401, and the token opens these routes alone — gives the step up; the task must be this worker's, under the secret its claim was answered with"),

        // Published deliberately, with the response shaped so that reaching it discloses nothing else.
        ("GET", "/api/v1/public/photos", "pictures an administrator published, carrying no position"),
        ("GET", "/api/v1/public/qr/{code}", "a code printed on a cave label, answering only with this installation's name"),
    ];

    /// <summary>
    /// The recorded set and the routed set are the same set.
    /// </summary>
    /// <remarks>
    /// Deliberately not a count, and deliberately not a check that each recorded route is
    /// anonymous. Three of these are anonymous because the group they sit in is, so a route added
    /// to one of those groups is anonymous the moment it is written, with nothing at its own call
    /// site to notice — which is the way this surface actually grows.
    /// </remarks>
    [Fact]
    public void The_anonymous_surface_is_exactly_what_is_recorded()
    {
        var routed = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.Ordinal) == true)
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .SelectMany(
                e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"],
                (e, method) => $"{method} {e.RoutePattern.RawText}")
            .ToHashSet(StringComparer.Ordinal);

        // If this ever reads zero the comparison below proves nothing, so it is stated as a fact.
        routed.Count.ShouldBeGreaterThan(0);

        var recorded = Recorded.Select(r => $"{r.Method} {r.Route}").ToHashSet(StringComparer.Ordinal);

        var added = routed.Except(recorded).Order(StringComparer.Ordinal).ToList();
        var gone = recorded.Except(routed).Order(StringComparer.Ordinal).ToList();

        added.ShouldBeEmpty(
            "these routes answer a caller with no credentials and are not in the recorded list — "
            + "widen the record deliberately, with the reason, or take the route back off the surface");
        gone.ShouldBeEmpty(
            "these routes are recorded as anonymous but are not — if that is intended, take them "
            + "out of the record so it keeps describing the surface");
    }

    /// <summary>
    /// And the default itself: everything under the versioned API that is not on that list
    /// refuses a caller carrying nothing. Asserted so the list above is a list of exceptions to a
    /// rule that is proved to exist, rather than a list standing on its own.
    /// </summary>
    [Fact]
    public void Everything_else_under_the_versioned_api_requires_authorization()
    {
        var guarded = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.Ordinal) == true)
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .ToList();

        guarded.Count.ShouldBeGreaterThan(100);
        guarded.ShouldAllBe(e => e.Metadata.GetMetadata<IAuthorizeData>() != null);
    }

    /// <summary>
    /// Every route of the published-trip surface is read under that surface's one window.
    /// </summary>
    /// <remarks>
    /// Asserted against the routing table rather than exercised, for the reason the surface
    /// itself is: the window is attached at each call site, so a fifth route added beside these
    /// four is outside it the moment it is written, and a <c>RequireRateLimiting</c> dropped from
    /// one of them changes no answer any other test reads. The policy name is the literal the
    /// registration uses. That the policy behind it is really registered, and bound to the setting
    /// an installation sizes it with, is proved where the window is tightened until it trips.
    /// </remarks>
    [Fact]
    public void Every_published_trip_route_is_under_the_published_trip_window()
    {
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/public/trips", StringComparison.Ordinal) == true)
            .ToList();

        // The four, named, so a route that leaves the prefix — and with it this check — is noticed.
        routes.Select(e => e.RoutePattern.RawText!).Order(StringComparer.Ordinal).ShouldBe(
        [
            "/api/v1/public/trips/{token}",
            "/api/v1/public/trips/{token}/live",
            "/api/v1/public/trips/{token}/past",
            "/api/v1/public/trips/{token}/past/{tripLogId:guid}",
        ]);

        foreach (var route in routes)
        {
            var window = route.Metadata.GetMetadata<EnableRateLimitingAttribute>();
            window.ShouldNotBeNull($"{route.RoutePattern.RawText} is read under no window");
            window.PolicyName.ShouldBe("public-trip", route.RoutePattern.RawText);
            route.Metadata.GetMetadata<DisableRateLimitingAttribute>().ShouldBeNull(
                $"{route.RoutePattern.RawText} switches its window off again");
        }
    }

    public void Dispose() => factory.Dispose();
}
