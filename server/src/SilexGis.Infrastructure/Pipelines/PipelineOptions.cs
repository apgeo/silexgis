// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// The repository builds: whether this installation offers them, how often watched branches are
/// looked at, and the bounds on what one build may fetch.
/// </summary>
/// <remarks>
/// Experimental and off unless switched on. Builds compile with the installation's survey
/// compiler, so a build needs that too; without it a build is fetched and archived and says it
/// was not compiled, as an upload does.
/// </remarks>
public sealed class PipelineOptions
{
    public const string SectionName = "Pipeline";

    /// <summary>Whether repository builds are offered. Off, their routes answer not-found and nothing is watched.</summary>
    public bool Enabled { get; set; }

    /// <summary>How often the watched branches are looked at. Zero or negative watches nothing; builds are then only asked for.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long one call to git may take before it is stopped.</summary>
    public TimeSpan GitTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The most one commit's files may hold, unpacked. The same bound the survey compiler's
    /// service puts on a project, so a commit that fits here fits there.
    /// </summary>
    public long MaxRepositoryBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>The most files one commit may hold.</summary>
    public int MaxRepositoryFiles { get; set; } = 20_000;

    /// <summary>
    /// Whether a repository may be named by a path on this server (<c>file://</c>) as well as by
    /// an <c>https://</c> address. Off: a path would let whoever links a repository read any
    /// repository the application's account can. For a mirror kept on the same machine, and for
    /// tests.
    /// </summary>
    public bool AllowLocalRepositories { get; set; }

    /// <summary>
    /// Whether an https address may name a host on this server's own networks (loopback, private,
    /// link-local, shared). Off: a build cannot be used to look into the network the server sits
    /// in. For a git server kept on the same network.
    /// </summary>
    public bool AllowPrivateAddresses { get; set; }

    /// <summary>The scale drawings are made at when a project names none, as 1 to this.</summary>
    public int DefaultScale { get; set; } = 500;

    /// <summary>Where a step's folders are made; empty for <c>pipeline-work</c> under the file store's root.</summary>
    public string WorkDir { get; set; } = string.Empty;

    /// <summary>Where the files steps write are kept, by their hash; empty for <c>pipeline-store</c> under the file store's root.</summary>
    public string StorePath { get; set; } = string.Empty;

    /// <summary>A step is not started while the store's disk has less free space than this.</summary>
    public long StoreMinFreeBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>The most bytes of log one step keeps; the rest is cut.</summary>
    public long MaxStepLogBytes { get; set; } = 8L * 1024 * 1024;

    /// <summary>
    /// How long a stored file no build names any more, last written or touched more than this long
    /// ago, is kept by a clean-up queued because free space ran short. Never under ten minutes. The
    /// daily clean-up keeps such a file for a day. How many builds are kept, and how much space they
    /// may take, are administrators' settings (<c>RepositoryBuildLimitSettings</c>), whose starting
    /// values are read from this same section.
    /// </summary>
    public TimeSpan StoreUrgentGrace { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long a step asked to stop is given before the engine stops waiting for it.</summary>
    public TimeSpan CancelGrace { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How many step workers this process runs, each one step at a time. Two builds of two
    /// repositories then run side by side; one repository still has one build at a time. A step that
    /// was offered to build workers keeps none of them busy.
    /// </summary>
    public int StepWorkers { get; set; } = 2;

    /// <summary>
    /// How long a compile waits for a free compiler before the queue tries its step again. Each such
    /// wait spends one of the step's attempts, which is why it is minutes and not hours: a step parked
    /// for an hour three times would hold its worker for three hours and have no attempt left for a
    /// failure that really is in passing.
    /// </summary>
    public TimeSpan CompileQueueWait { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The most targets one linked repository may have; held to one to sixteen. A definition with
    /// more is refused when it is saved and when it is read from the repository's file.
    /// </summary>
    public int MaxTargets { get; set; } = 8;

    /// <summary>
    /// Whether a link may be set to publish every successful build with nobody looking. Off: the
    /// choice is not offered, and a link already set so pauses at its next release until somebody
    /// publishes by hand or chooses another mode. Off by default, because it publishes commits nobody
    /// approved.
    /// </summary>
    public bool PublishEveryBuildOffered { get; set; }

    /// <summary>
    /// Whether published build files may be shared through public addresses at all. Off: every
    /// public address answers not-found and no share can be made or changed; the rows stay. Read at
    /// every read and every act, never cached. Off by default, because a disclosure cannot be undone.
    /// </summary>
    public bool PublicSharing { get; set; }

    /// <summary>Requests a minute per client address on a share's page. Zero or less refuses to start.</summary>
    public int PublicSharingRateLimitPerMinute { get; set; } = 120;

    /// <summary>
    /// Requests a minute per client address on a share's files, counted apart from the page: one
    /// file fetched in ranges is many requests. Zero or less refuses to start.
    /// </summary>
    public int PublicSharingFileRateLimitPerMinute { get; set; } = 600;

    /// <summary>How many public files are being sent at once, for the whole installation; held to one to sixty-four.</summary>
    public int PublicSharingMaxConcurrentDownloads { get; set; } = 8;

    /// <summary>
    /// How many public files one client address is sent at once, inside the installation's limit; held
    /// to one to that limit.
    /// </summary>
    public int PublicSharingMaxConcurrentDownloadsPerAddress { get; set; } = 2;

    /// <summary>
    /// The longest one public file, or one zip of a share, may take to be sent, in seconds; a reader slower than that is cut
    /// off and its place given back. Held to one to a day.
    /// </summary>
    public int PublicSharingMaxDownloadSeconds { get; set; } = 1800;

    /// <summary>
    /// The most the files of one share may come to, in megabytes, for the page to offer them all as one
    /// zip; above it each file is fetched by itself. Zero offers no zip. Held to zero to 4000, which a
    /// zip any program opens can hold.
    /// </summary>
    public int PublicSharingMaxArchiveMegabytes { get; set; } = 1024;

    /// <summary>
    /// The longest a share may stay open, in days, judged at every read as well; zero for no
    /// maximum. Lowering it closes shares older than the new maximum.
    /// </summary>
    public int PublicSharingMaxLifetimeDays { get; set; }

    /// <summary>
    /// How often messages to outside addresses are sent, in seconds. Zero or less sends none and
    /// records no event, so nothing queues for a worker that does not run.
    /// </summary>
    public int WebhookPollSeconds { get; set; } = 15;

    /// <summary>How long one attempt to send a message may take, in seconds; held to one to sixty.</summary>
    public int WebhookTimeoutSeconds { get; set; } = 10;

    /// <summary>How long ended events and their deliveries are kept, in days; held to one to 365.</summary>
    public int WebhookKeepDays { get; set; } = 30;

    /// <summary>
    /// For development and tests only: lets a message go over <c>http</c> and to an address inside
    /// the server's own networks. Off, both are refused.
    /// </summary>
    public bool WebhookAllowInternalAddresses { get; set; }

    /// <summary>
    /// The images a repository's commands may run in, each with a command runner of its own beside
    /// the application. Empty, the default, no repository runs any command.
    /// </summary>
    public IList<ShellImageOptions> ShellImages { get; } = [];

    /// <summary>The image offered under <paramref name="name"/>; null when there is none, or its entry is incomplete.</summary>
    public ShellImageOptions? ShellImage(string name) =>
        ShellImages.FirstOrDefault(i => i.Usable && string.Equals(i.Name, name, StringComparison.Ordinal));

    /// <summary>Whether events are recorded and messages sent at all.</summary>
    public bool WebhookDeliveryOn => WebhookPollSeconds > 0;

    /// <summary><see cref="PublicSharingMaxConcurrentDownloads"/>, held to one to sixty-four.</summary>
    public int EffectivePublicSharingMaxConcurrentDownloads => Math.Clamp(PublicSharingMaxConcurrentDownloads, 1, 64);

    /// <summary><see cref="PublicSharingMaxConcurrentDownloadsPerAddress"/>, held to one to the installation's limit.</summary>
    public int EffectivePublicSharingMaxConcurrentDownloadsPerAddress =>
        Math.Clamp(PublicSharingMaxConcurrentDownloadsPerAddress, 1, EffectivePublicSharingMaxConcurrentDownloads);

    /// <summary><see cref="PublicSharingMaxDownloadSeconds"/>, held to one second to a day.</summary>
    public TimeSpan EffectivePublicSharingMaxDownload => TimeSpan.FromSeconds(Math.Clamp(PublicSharingMaxDownloadSeconds, 1, 86_400));

    /// <summary><see cref="PublicSharingMaxArchiveMegabytes"/> in bytes, held to zero to 4000 megabytes.</summary>
    public long EffectivePublicSharingMaxArchiveBytes => Math.Clamp(PublicSharingMaxArchiveMegabytes, 0, 4000) * 1024L * 1024L;

    /// <summary><see cref="WebhookTimeoutSeconds"/>, held to one to sixty.</summary>
    public int EffectiveWebhookTimeoutSeconds => Math.Clamp(WebhookTimeoutSeconds, 1, 60);

    /// <summary><see cref="WebhookKeepDays"/>, held to one to 365.</summary>
    public int EffectiveWebhookKeepDays => Math.Clamp(WebhookKeepDays, 1, 365);

    /// <summary><see cref="PublicSharingMaxLifetimeDays"/>, never negative; zero for no maximum.</summary>
    public int EffectivePublicSharingMaxLifetimeDays => Math.Max(PublicSharingMaxLifetimeDays, 0);

    /// <summary>The shortest <see cref="StoreUrgentGrace"/> honoured.</summary>
    public static readonly TimeSpan MinStoreUrgentGrace = TimeSpan.FromMinutes(10);

    /// <summary><see cref="StoreUrgentGrace"/>, never under <see cref="MinStoreUrgentGrace"/>.</summary>
    public TimeSpan EffectiveStoreUrgentGrace => StoreUrgentGrace < MinStoreUrgentGrace ? MinStoreUrgentGrace : StoreUrgentGrace;

    /// <summary><see cref="StepWorkers"/>, held to one to eight.</summary>
    public int EffectiveStepWorkers => Math.Clamp(StepWorkers, 1, 8);

    /// <summary><see cref="MaxTargets"/>, held to one to sixteen.</summary>
    public int EffectiveMaxTargets => Math.Clamp(MaxTargets, 1, 16);

    /// <summary><see cref="CompileQueueWait"/>, never negative.</summary>
    public TimeSpan EffectiveCompileQueueWait => CompileQueueWait < TimeSpan.Zero ? TimeSpan.Zero : CompileQueueWait;

    /// <summary>The work folder, resolved against the file store's root when it is not set.</summary>
    public string WorkRoot(string filesRoot) => Resolve(WorkDir, filesRoot, "pipeline-work");

    /// <summary>The store's folder, resolved against the file store's root when it is not set.</summary>
    public string StoreRoot(string filesRoot) => Resolve(StorePath, filesRoot, "pipeline-store");

    private static string Resolve(string configured, string filesRoot, string defaultName) =>
        string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Path.GetFullPath(filesRoot, AppContext.BaseDirectory), defaultName)
            : Path.GetFullPath(configured, AppContext.BaseDirectory);
}

/// <summary>An image the operator offers a repository's commands.</summary>
public sealed partial class ShellImageOptions
{
    /// <summary>What a pipeline file calls it: as an id is written there, small letters, digits and single hyphens.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The image the runner was built from, by its digest: <c>name@sha256:</c> and 64 digits.</summary>
    public string Image { get; set; } = string.Empty;

    /// <summary>The folder the application and that image's runner share, and nothing else.</summary>
    public string WorkDir { get; set; } = string.Empty;

    /// <summary>
    /// Whether the entry says all three things as they must be said. An image named by a tag alone is
    /// not usable: a tag can be another image tomorrow.
    /// </summary>
    public bool Usable => PlainName().IsMatch(Name) && PinnedImage().IsMatch(Image) && Path.IsPathFullyQualified(WorkDir);

    [GeneratedRegex(@"\A(?=.{1,40}\z)[a-z](?:-?[a-z0-9])*\z")]
    private static partial Regex PlainName();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._/:-]{0,300}@sha256:[0-9a-f]{64}\z")]
    private static partial Regex PinnedImage();
}
