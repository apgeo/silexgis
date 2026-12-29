// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { JOIN_BUSY_CODE, queryKeys, useBuildPipelineProject, type PipelineJoin } from '../../../api/hooks.ts';
import Button from '../../Button.tsx';
import { pipelineRequestErrorText } from '../pipelineProblems.ts';

/** Builds the project as it is, so that there is something to compare a trial with and a model to point at. */
export default function BuildFirstButton({ join, testId }: { join: PipelineJoin; testId: string }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const build = useBuildPipelineProject(join.caveId);
  const under = join.trial?.status === 'queued' || join.trial?.status === 'running';

  const start = async () => {
    try {
      await build.mutateAsync(join.projectId);
      message.success(t('pipelineJoin.buildQueued'));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
    void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineJoin(join.id), exact: true });
  };

  return (
    <Button size="small" onClick={() => void start()} loading={build.isPending} disabled={join.cannotTryCode === JOIN_BUSY_CODE || under} data-testid={testId}>
      {t('pipelineJoin.buildFirst')}
    </Button>
  );
}
