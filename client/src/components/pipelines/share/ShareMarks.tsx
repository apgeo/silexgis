// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex, Tag, Tooltip, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { shareIsMarked, type PipelineShare } from '../../../api/hooks/pipelineShares.ts';

/**
 * The mark of a share of files of a cave whose location is protected: who confirmed that they may be
 * public, when, for which caves, and whether that person has lost a right it needs. Shown wherever a
 * share is listed, for the people who manage it and for the administrators.
 */
export function ProtectedCaveMark({ share }: { share: PipelineShare }) {
  const { t, i18n } = useTranslation();
  const protection = share.protection;
  if (!protection) {
    return null;
  }

  const date = (value: string) => new Date(value).toLocaleDateString(i18n.language);
  return (
    <Flex vertical gap={2} data-testid={`pipeline-share-protected-${share.id}`}>
      <Tooltip title={t('pipelines.share.protected.markHint', { caves: protection.caves.join(', '), interpolation: { escapeValue: false } })}>
        <Tag color="red">{t('pipelines.share.protected.mark')}</Tag>
      </Tooltip>
      <Typography.Text type="secondary">
        {protection.confirmedBy
          ? t('pipelines.share.protected.by', {
              name: protection.confirmedBy.name,
              date: date(protection.confirmedAt),
              interpolation: { escapeValue: false },
            })
          : t('pipelines.share.protected.byNobody', { date: date(protection.confirmedAt) })}
      </Typography.Text>
      {protection.lapsedAt && (
        <Typography.Text type="warning">{t('pipelines.share.protected.lapsed', { date: date(protection.lapsedAt) })}</Typography.Text>
      )}
    </Flex>
  );
}

/**
 * The caves a share's files were made over and its repository is not linked to any more. One the
 * reader may not see is not named, only said to be there.
 */
export function HeldCavesMark({ share }: { share: PipelineShare }) {
  const { t } = useTranslation();
  if (share.heldCaves.length === 0 && !share.caveWithheld) {
    return null;
  }

  return (
    <Flex vertical gap={2} data-testid={`pipeline-share-held-${share.id}`}>
      {share.heldCaves.length > 0 && (
        <Typography.Text type="warning">
          {t('pipelines.share.heldMark', { caves: share.heldCaves.join(', '), interpolation: { escapeValue: false } })}
        </Typography.Text>
      )}
      {share.caveWithheld && <Typography.Text type="warning">{t('pipelines.share.withheldMark')}</Typography.Text>}
    </Flex>
  );
}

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
