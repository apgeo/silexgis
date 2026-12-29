// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { DownloadOutlined } from '@ant-design/icons';
import { Alert, App, Card, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useLookAgainAtJoin, type PipelineJoin } from '../../../api/hooks.ts';
import { DownloadError, downloadFile, pipelineJoinDownloadUrl } from '../../../api/download.ts';
import Button from '../../Button.tsx';
import { POSITION_CODE } from './findingLevels.ts';
import { findingText, isNotChecked, isRepositoryChanged, joinRequestErrorText } from './joinTexts.ts';

/**
 * Takes the changed files. Whoever reads the repository reads the position these may hold, so that
 * is said before the button, and so is whether a build ever tried them.
 */
export default function JoinDownload({ join, held, onRepositoryChanged }: { join: PipelineJoin; held: boolean; onRepositoryChanged: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const lookAgain = useLookAgainAtJoin(join.id);
  const [taking, setTaking] = useState(false);
  const can = join.canDownload && !held;
  const trial = join.trial?.current ? join.trial.status : null;

  const take = async () => {
    setTaking(true);
    try {
      await downloadFile(pipelineJoinDownloadUrl(join.id));
    } catch (error) {
      if (isRepositoryChanged(error)) {
        onRepositoryChanged();
      } else {
        if (isNotChecked(error)) {
          lookAgain();
        }
        message.error(error instanceof DownloadError && error.code ? joinRequestErrorText(error, t) : t('pipelineJoin.downloadFailed'));
      }
    } finally {
      setTaking(false);
    }
  };

  return (
    <Card size="small" title={t('pipelineJoin.downloadTitle')} data-testid="join-download-card">
      <Flex vertical gap={12}>
        <Typography.Text type="secondary">{t('pipelineJoin.downloadExplain')}</Typography.Text>
        {can && join.check?.positionInFiles && (
          <Alert type="warning" showIcon title={findingText({ code: POSITION_CODE }, t)} data-testid="join-download-position" />
        )}
        <Flex gap={8} align="center" wrap>
          <Button icon={<DownloadOutlined />} disabled={!can} loading={taking} onClick={() => void take()} data-testid="join-download">
            {t('pipelineJoin.download')}
          </Button>
          <Typography.Text type={can && trial !== 'succeeded' ? 'warning' : 'secondary'} data-testid="join-download-state">
            {!can
              ? t('pipelineJoin.downloadNotYet')
              : t(trial === 'succeeded' ? 'pipelineJoin.tried' : trial === 'failed' ? 'pipelineJoin.triedFailed' : 'pipelineJoin.notTried')}
          </Typography.Text>
        </Flex>
      </Flex>
    </Card>
  );
}
