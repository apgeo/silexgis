// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Tooltip } from 'antd';
import { useTranslation } from 'react-i18next';
import { usePipelineSlotByEntity, type PipelineSlotEntityKind } from '../../api/hooks.ts';

/**
 * A replace button's hint: of a sheet or a layer a repository writes, also that the next publication
 * puts the repository's file back — the change made here lasts only until then.
 */
export default function ReplaceFileTooltip({ kind, id, children }: { kind: PipelineSlotEntityKind; id: string; children: ReactNode }) {
  const { t } = useTranslation();
  const { data: writtenBy } = usePipelineSlotByEntity(kind, id);
  return (
    <Tooltip
      title={
        writtenBy ? (
          <span data-testid="replaced-by-repository">
            {t('geodata.replaceFile')} — {t('geodata.replacedByRepository')}
          </span>
        ) : (
          t('geodata.replaceFile')
        )
      }
    >
      {children}
    </Tooltip>
  );
}
