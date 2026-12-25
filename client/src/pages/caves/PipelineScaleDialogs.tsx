// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, InputNumber, Modal, Radio, Space, Spin, Typography, type ButtonProps } from 'antd';
import { useTranslation } from 'react-i18next';
import {
  useBuildPipelineProject,
  usePipelineScaleChange,
  useTryPipelineScale,
  useUsePipelineScale,
  type PipelineMapTooLarge,
  type PipelineRun,
  type PipelineScaleProposal,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import { pipelineRequestErrorText } from '../../components/pipelines/pipelineProblems.ts';
import { MAX_TRIAL_SCALE, scaleText } from './pipelineScale.ts';

/** A length on paper in metres, to one decimal: "3.2". */
const metres = (value: number, language: string) =>
  value.toLocaleString(language, { minimumFractionDigits: 1, maximumFractionDigits: 1 });

/**
 * The line a build whose map was too large for its page shows: the scale, about how large the page
 * would have been, and that the rest was made; and, when by Therion's own limit no scale fits, that
 * there is none to try and where to look instead.
 */
export function MapTooLargeLine({ tooLarge }: { tooLarge: PipelineMapTooLarge }) {
  const { t, i18n } = useTranslation();
  const scale = scaleText(tooLarge.drawnAt);
  return (
    <Typography.Text type="warning">
      {tooLarge.pageLongestM != null
        ? t('pipelines.trial.tooLarge', { scale, size: metres(tooLarge.pageLongestM, i18n.language) })
        : t('pipelines.trial.tooLargeNoSize', { scale })}
      {tooLarge.noScaleFits && ` ${t('pipelines.trial.noScaleFits', { max: scaleText(MAX_TRIAL_SCALE) })}`}
    </Typography.Text>
  );
}

/** What a proposed scale reads as in the list: the scale, and the plan's size there when known. */
function ProposalLabel({ proposal }: { proposal: PipelineScaleProposal }) {
  const { t, i18n } = useTranslation();
  const scale = scaleText(proposal.scale);
  return proposal.widthM != null && proposal.heightM != null
    ? t('pipelines.trial.proposal', {
        scale,
        width: metres(proposal.widthM, i18n.language),
        height: metres(proposal.heightM, i18n.language),
      })
    : scale;
}

/**
 * Trying a build whose map was too large for its page again at a smaller scale: the scales the
 * server reckons fit, and a scale of the reader's own. It says before anything starts that a trial
 * changes neither the repository nor the survey.
 */
export function TrialScaleDialog({ run, projectId, onClose }: { run: PipelineRun; projectId: string; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const tooLarge = run.mapTooLarge!;
  const proposals = tooLarge.proposals;
  const [choice, setChoice] = useState<number | 'own'>(proposals[0]?.scale ?? 'own');
  const [own, setOwn] = useState<number | null>(null);
  const trial = useTryPipelineScale(projectId);
  const scale = choice === 'own' ? own : choice;
  const valid = scale != null && Number.isInteger(scale) && scale > tooLarge.drawnAt && scale <= MAX_TRIAL_SCALE;

  const start = async () => {
    if (!valid) {
      return;
    }
    try {
      await trial.mutateAsync({ runId: run.id, scale });
      message.success(t('pipelines.trial.queued'));
      onClose();
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <Modal
      open
      title={t('pipelines.trial.title')}
      okText={t('pipelines.trial.start')}
      okButtonProps={{ disabled: !valid, 'data-testid': 'pipeline-trial-start' } as ButtonProps}
      onOk={() => void start()}
      confirmLoading={trial.isPending}
      onCancel={onClose}
      destroyOnHidden
    >
      <Flex vertical gap={12}>
        <MapTooLargeLine tooLarge={tooLarge} />
        <Typography.Paragraph type="secondary" style={{ marginBottom: 0 }}>
          {t('pipelines.trial.explanation')}
        </Typography.Paragraph>
        <Radio.Group value={choice} onChange={(event) => setChoice(event.target.value as number | 'own')}>
          <Flex vertical gap={8}>
            {proposals.map((proposal) => (
              <Radio key={proposal.scale} value={proposal.scale} data-testid={`pipeline-trial-scale-${proposal.scale}`}>
                <ProposalLabel proposal={proposal} />
              </Radio>
            ))}
            <Radio value="own" data-testid="pipeline-trial-scale-own">
              <Flex gap={8} align="center" wrap>
                {t('pipelines.trial.ownScale')}
                {/* No min or max: a number out of range is kept and said to be, not quietly replaced. */}
                <Space.Compact>
                  <Space.Addon>1:</Space.Addon>
                  <InputNumber
                    precision={0}
                    value={own}
                    onFocus={() => setChoice('own')}
                    onChange={(value) => {
                      setChoice('own');
                      setOwn(typeof value === 'number' ? value : null);
                    }}
                    aria-label={t('pipelines.trial.ownScale')}
                    data-testid="pipeline-trial-own-value"
                  />
                </Space.Compact>
              </Flex>
            </Radio>
          </Flex>
        </Radio.Group>
        {choice === 'own' && own != null && !valid && (
          <Typography.Text type="danger">{t('pipelines.trial.ownScaleInvalid', { max: MAX_TRIAL_SCALE, drawnAt: tooLarge.drawnAt })}</Typography.Text>
        )}
      </Flex>
    </Modal>
  );
}

/**
 * Taking a trial build's scale for good. Where the link's settings give the scale, they are
 * changed — by somebody who may change them — and the repository is built again, which reuses the
 * trial's compile. Where the repository's own files give it, the file and the line to change are
 * shown with a copy of the line, since SilexGIS does not write to a repository.
 */
export function UseScaleDialog({
  run,
  caveId,
  projectId,
  canBuild,
  onClose,
}: {
  run: PipelineRun;
  caveId: string;
  projectId: string;
  canBuild: boolean;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: change, error } = usePipelineScaleChange(run.id, true);
  const use = useUsePipelineScale(caveId, projectId);
  const build = useBuildPipelineProject(caveId);
  const scale = scaleText(run.trialScale ?? 0);

  const apply = async () => {
    try {
      await use.mutateAsync(run.id);
      if (canBuild) {
        await build.mutateAsync(projectId);
        message.success(t('pipelines.trial.usedAndBuilding', { scale }));
      } else {
        message.success(t('pipelines.trial.used', { scale }));
      }
      onClose();
    } catch (failure) {
      message.error(pipelineRequestErrorText(failure, t));
    }
  };

  const settingsButton = (primary: boolean) => (
    <Button
      type={primary ? 'primary' : 'default'}
      disabled={!change?.canEdit}
      loading={use.isPending || build.isPending}
      onClick={() => void apply()}
      data-testid="pipeline-use-scale-confirm"
    >
      {t('pipelines.trial.useInSettings', { scale })}
    </Button>
  );

  return (
    <Modal open title={t('pipelines.trial.useTitle', { scale })} footer={null} onCancel={onClose} destroyOnHidden>
      {error ? (
        <Alert type="error" showIcon title={pipelineRequestErrorText(error, t)} />
      ) : !change ? (
        <Spin />
      ) : (
        <Flex vertical gap={12} data-testid="pipeline-scale-change">
          {change.where === 'settings' ? (
            <Typography.Paragraph style={{ marginBottom: 0 }}>
              {t(canBuild ? 'pipelines.trial.settingsExplanationBuild' : 'pipelines.trial.settingsExplanation', { scale })}
            </Typography.Paragraph>
          ) : (
            <>
              <Typography.Paragraph style={{ marginBottom: 0 }}>
                {change.line != null
                  ? t(change.adds ? 'pipelines.trial.repositoryAddAfter' : 'pipelines.trial.repositoryChangeLine', {
                      file: change.path ?? '',
                      line: change.line,
                    })
                  : t('pipelines.trial.repositoryChangeFile', { file: change.path ?? '' })}
              </Typography.Paragraph>
              <Typography.Paragraph code copyable={{ text: change.text ?? '' }} data-testid="pipeline-scale-change-text">
                {change.text}
              </Typography.Paragraph>
              <Typography.Text type="secondary">
                {t(change.where === 'layout' ? 'pipelines.trial.repositoryLayoutHint' : 'pipelines.trial.repositoryFileHint')}
              </Typography.Text>
              {change.inSettings && (
                <Typography.Text type="secondary">{t('pipelines.trial.orInSettings', { scale })}</Typography.Text>
              )}
            </>
          )}
          {change.inSettings && !change.canEdit && <Alert type="info" showIcon title={t('pipelines.trial.editRequired')} />}
          <Flex gap={8} justify="flex-end">
            <Button onClick={onClose}>{t('common.close')}</Button>
            {change.inSettings && settingsButton(change.where === 'settings')}
          </Flex>
        </Flex>
      )}
    </Modal>
  );
}
