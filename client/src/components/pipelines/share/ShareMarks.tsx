// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex, Tag, Tooltip } from 'antd';
import { useTranslation } from 'react-i18next';
import { shareIsMarked, type PipelineShare } from '../../../api/hooks/pipelineShares.ts';

/**
 * The marks of a share that is public already but changed after a full administrator last looked at
 * it — a file published since, or its title, text or end date — each with its date. They stay until a
 * full administrator looks again; they never close the share.
 */
export default function ShareMarks({ share }: { share: PipelineShare }) {
  const { t } = useTranslation();
  if (!shareIsMarked(share)) {
    return null;
  }

  return (
    <Tooltip title={t('pipelines.share.marks.hint')}>
      <Flex vertical gap={2} data-testid={`pipeline-share-marks-${share.id}`}>
        {share.publishedSinceOpenedAt && (
          <Tag color="orange" data-testid={`pipeline-share-mark-published-${share.id}`}>
            {t('pipelines.share.marks.published', { date: new Date(share.publishedSinceOpenedAt).toLocaleDateString() })}
          </Tag>
        )}
        {share.changedSinceOpenedAt && (
          <Tag color="orange" data-testid={`pipeline-share-mark-changed-${share.id}`}>
            {t('pipelines.share.marks.changed', { date: new Date(share.changedSinceOpenedAt).toLocaleDateString() })}
          </Tag>
        )}
      </Flex>
    </Tooltip>
  );
}
