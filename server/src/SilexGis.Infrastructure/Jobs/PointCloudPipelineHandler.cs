// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// The survey upload run under the kind a point cloud is queued as. The run is the survey
/// upload's — the same stages, writes and notices, branching on the upload's origin — and only
/// the kind differs, because the kind is what puts the job on the scans' lane, where a wait
/// of minutes to hours on the worker stands in front of nothing anybody is watching.
/// </summary>
public sealed class PointCloudPipelineHandler(
    SilexGisDbContext db,
    IFileStore fileStore,
    ISurveyCompiler compiler,
    CompileTurns turns,
    IOptions<SurveyUploadOptions> options,
    IOptions<SurveyCompilerOptions> compilerOptions,
    IOptions<Pipelines.PipelineOptions> pipelineOptions,
    IOptions<FilesOptions> filesOptions,
    SurveyUploadArtefactStore artefacts,
    FeatureWriteService features,
    PointCloudProcessing pointClouds,
    ILogger<SurveyUploadPipelineHandler> logger)
    : SurveyUploadPipelineHandler(
        db, fileStore, compiler, turns, options, compilerOptions, pipelineOptions, filesOptions, artefacts, features, pointClouds, logger)
{
    public override string Kind => ProcessingJobKinds.PointCloudPipeline;

    public override bool RetriesPassingFailures => true;

    /// <summary>
    /// A database that is away for a moment ends no scan's run. The job goes back to the queue with the
    /// step it was in still open, and is taken up as after a restart: a step the worker has finished in
    /// the meantime is stored then, from its directory. So it is allowed as often as a run may lose its
    /// application, the two counted together. Any other failure is the run's last word at once.
    /// </summary>
    public override bool RunsAgainAfter(ProcessingJob job, Exception failure, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        return !ct.IsCancellationRequested
            && job.Attempts < ScanJobWorker.LostRunnersAllowed
            && JobRetry.IsPassingOfDatabase(failure);
    }
}
