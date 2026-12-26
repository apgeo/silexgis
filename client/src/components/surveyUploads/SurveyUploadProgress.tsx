// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Flex, Progress, Steps, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { StageProgress, SurveyUploadArtefactView, SurveyUploadStatus } from '../../api/hooks.ts';
import SurveyUploadArtefacts from './SurveyUploadArtefacts.tsx';
import { currentStageIndex } from './currentStage.ts';
import { SURVEY_UPLOAD_STOPPED, surveyUploadRunErrorText } from './surveyUploadProblems.ts';

/** What the view needs from either answer — the signed-in status or the public envelope. */
export interface SurveyUploadProgressView {
  status: SurveyUploadStatus;
  progress: number;
  message: string | null;
  error: { code: string; message: string | null } | null;
  stages: StageProgress[];
  artefacts: readonly SurveyUploadArtefactView[];
  /** Whether the run stopped before a step done on another computer: ended, but not finished. */
  awaitingExternal?: boolean;
  /** Whether somebody asked the run to stop and it has not ended yet. */
  stopping?: boolean;
}

const COMPILE_FAILED = 'survey_pipeline.compile_failed';

const STEP_STATUS = {
  done: 'finish',
  active: 'process',
  pending: 'wait',
  failed: 'error',
  skipped: 'wait',
} as const;

/** A cloud's five stages fit beside their numbers in either language; a recording has eight. */
const MOST_STAGES_WITH_NAMES_BESIDE = 5;

/**
 * How far a run has got: the bar, the stages each with their own state, what the server last said,
 * how it ended, and what it produced.
 *
 * Shared by the signed-in status page and the public result page so the two cannot drift apart —
 * everything here is allowed to be shown to someone with only the link. The log is drawn by each
 * page under this panel, and the input files and the team by the signed-in page alone; `logShown`
 * says whether the page draws a log, so a failed compile's sentence points to one only when it is
 * there to read.
 *
 * Stages are drawn as the steps themselves so a run that stopped early leaves the later ones
 * plainly unvisited. The bar never animates by itself: an animation promises a rate the server
 * does not give.
 *
 * A run somebody stopped is recorded as ended without success and is no failure: nothing here is
 * red for it, and a page that can run the upload again says what that does.
 */
export default function SurveyUploadProgressPanel({
  view,
  logShown,
  canRerun = false,
}: {
  view: SurveyUploadProgressView;
  logShown: boolean;
  /** Whether the page this is on offers this reader to run the upload again. */
  canRerun?: boolean;
}) {
  const { t } = useTranslation();
  const stopped = view.status === 'failed' && view.error?.code === SURVEY_UPLOAD_STOPPED;
  const failed = view.status === 'failed' && !stopped;
  const awaiting = view.awaitingExternal === true;
  const succeeded = view.status === 'succeeded' && !awaiting;
  const errorText = !view.error
    ? null
    : view.error.code === COMPILE_FAILED && !logShown
      ? t('surveyUploads.problems.compileFailedNoLog')
      : surveyUploadRunErrorText(view.error.code, t);

  return (
    <Flex vertical gap={16} data-testid="survey-upload-progress">
      <Steps
        size="small"
        data-testid="survey-upload-stages"
        current={currentStageIndex(view.stages)}
        // Beside their numbers the names of a longer run have no room and break inside words.
        titlePlacement={view.stages.length > MOST_STAGES_WITH_NAMES_BESIDE ? 'vertical' : 'horizontal'}
        items={view.stages.map(({ stage, state }) => ({
          title: <span data-testid={`survey-upload-stage-${stage}`}>{t(`surveyUploads.stages.${stage}`)}</span>,
          status: stopped && state === 'failed' ? 'wait' : STEP_STATUS[state],
          content: state === 'skipped' ? t('surveyUploads.stageStates.skipped') : undefined,
        }))}
      />

      <Progress
        percent={view.progress}
        data-testid="survey-upload-percent"
        status={failed ? 'exception' : succeeded ? 'success' : 'normal'}
      />

      <Typography.Text type="secondary" data-testid="survey-upload-status">
        {awaiting
          ? t('surveyUploads.external.status')
          : stopped
            ? t('surveyUploads.stop.status')
            : view.stopping
              ? t('surveyUploads.stop.stopping')
              : t(`surveyUploads.status.${view.status}`)}
      </Typography.Text>

      {stopped ? (
        <Alert
          type="info"
          showIcon
          data-testid="survey-upload-stopped"
          title={canRerun ? t('surveyUploads.stop.stoppedRerun') : t('surveyUploads.problems.stopped')}
        />
      ) : failed && view.error ? (
        <Alert
          type="error"
          showIcon
          data-testid="survey-upload-error"
          title={errorText ?? view.error.message ?? t('surveyUploads.problems.unexpected')}
          description={
            <Flex vertical gap={4}>
              {errorText && view.error.message && <span>{view.error.message}</span>}
              <Typography.Text type="secondary" code data-testid="survey-upload-error-code">
                {view.error.code}
              </Typography.Text>
            </Flex>
          }
        />
      ) : view.message ? (
        // A server with no compiler ends a run succeeded with a sentence saying so; it is a note
        // on a success, not a warning.
        <Alert
          type="info"
          showIcon
          data-testid="survey-upload-message"
          title={view.message}
        />
      ) : null}

      <div>
        <Typography.Text strong>{t('surveyUploads.artefacts.title')}</Typography.Text>
        <div style={{ marginTop: 8 }}>
          <SurveyUploadArtefacts
            artefacts={view.artefacts}
            running={view.status === 'queued' || view.status === 'running'}
          />
        </div>
      </div>
    </Flex>
  );
}
