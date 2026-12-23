// SPDX-License-Identifier: AGPL-3.0-or-later
import { Typography } from 'antd';
import { BranchesOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import { usePipelineSlotByEntity, type PipelineSlotEntityKind } from '../../api/hooks.ts';

/**
 * Which repository's publications write a thing, as the server answers "which link writes this?"
 * for a caller who may know it. Only what this line shows is named here; the answer carries more.
 */
export interface WrittenBySlot {
  projectName: string;
  /** Null while nothing it wrote has been published yet: a release that was rolled away, say. */
  lastRelease: number | null;
  /**
   * A live public share of the repository serves this thing's output. Said so that whoever replaces
   * or deletes the thing here knows the change reaches the public address too.
   */
  sharedPublicly?: boolean;
}

/**
 * "Written by the repository *Name* · release 12", under a map sheet, a vector layer, a 3D model or
 * a document that a repository publishes.
 *
 * Renders nothing when the answer is null — which is also what the server answers to a caller who
 * may not know the repository, so the line never tells anybody that a repository they cannot see
 * exists. Nor while the answer is still on its way.
 */
export default function WrittenByRepository({ slot }: { slot: WrittenBySlot | null | undefined }) {
  const { t } = useTranslation();
  if (!slot) {
    return null;
  }
  return (
    <Typography.Text type="secondary" data-testid="written-by-repository">
      <BranchesOutlined aria-hidden />{' '}
      {slot.lastRelease != null
        ? t('pipelines.writtenBy', { name: slot.projectName, number: slot.lastRelease })
        : t('pipelines.writtenByNoRelease', { name: slot.projectName })}
      {slot.sharedPublicly && (
        <>
          {' '}
          <span data-testid="written-by-repository-shared">{t('pipelines.share.alsoPublic')}</span>
        </>
      )}
    </Typography.Text>
  );
}

/**
 * The line for one thing, asked for it: under a row of a list, or on the thing's own page. The
 * question is the one a warning before a change a publication would undo asks too
 * (`usePipelineSlotByEntity`), so the line and the warning share one answer.
 */
export function EntityWrittenBy({ kind, id }: { kind: PipelineSlotEntityKind; id: string }) {
  const { data } = usePipelineSlotByEntity(kind, id);
  return <WrittenByRepository slot={data} />;
}
