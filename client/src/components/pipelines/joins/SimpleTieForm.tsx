// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { JoinSide, PipelineJoin } from '../../../api/hooks.ts';
import StationField from './StationField.tsx';
import { fieldFindings } from './findingLevels.ts';
import { simpleTieOf, withStation } from './joinRequest.ts';
import { findingText } from './joinTexts.ts';
import type { JoinDraft } from './useJoinDraft.ts';

/** The one tie of the short form: a point both surveys have, as each of them calls it. */
export default function SimpleTieForm({
  join,
  draft,
  proposals,
  extra,
  onChosen,
}: {
  join: PipelineJoin;
  draft: JoinDraft;
  proposals?: Partial<Record<JoinSide, { text: string }>>;
  extra?: (side: JoinSide, name: string) => ReactNode;
  /** Told of a station taken from the list, for the model to fly to it. */
  onChosen?: (side: JoinSide, name: string) => void;
}) {
  const { t } = useTranslation();
  const tie = simpleTieOf(draft.request) ?? { new: '', project: '' };
  const stops = draft.unsent
    ? undefined
    : fieldFindings(join, (field) => field.startsWith('ties'), (finding) => findingText(finding, t));
  const field = (side: JoinSide, label: string) => (
    <Flex vertical gap={4} style={{ flex: '1 1 260px', minWidth: 0 }}>
      <StationField
        join={join}
        side={side}
        label={label}
        value={tie[side]}
        onChange={(name) => {
          draft.edit(withStation(draft.request, 0, side, name));
          if (name !== '') {
            onChosen?.(side, name);
          }
        }}
        disabled={join.reading === null}
        proposal={proposals?.[side]}
        testId={`join-station-${side}`}
      />
      {tie[side] !== '' && extra?.(side, tie[side])}
    </Flex>
  );
  return (
    <Flex vertical gap={8}>
      <Typography.Text type="secondary">{t('pipelineJoin.stationsHint')}</Typography.Text>
      <Flex gap={16} wrap>
        {field('new', t('pipelineJoin.stationNew'))}
        {field('project', t('pipelineJoin.stationProject'))}
      </Flex>
      {(tie.new === '') !== (tie.project === '') && (
        <Typography.Text type="secondary" role="status" data-testid="join-choose-other">
          {t('pipelineJoin.chooseOther')}
        </Typography.Text>
      )}
      {stops && (
        <Typography.Text type="danger" data-testid="join-ties-error">
          {stops}
        </Typography.Text>
      )}
    </Flex>
  );
}
