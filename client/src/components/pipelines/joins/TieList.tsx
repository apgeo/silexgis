// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId, type ReactNode } from 'react';
import { ArrowDownOutlined, ArrowUpOutlined, CloseOutlined, DeleteOutlined } from '@ant-design/icons';
import { AutoComplete, Flex, Input, Segmented, Tag, Typography, theme } from 'antd';
import { useTranslation } from 'react-i18next';
import type { JoinRequest, JoinSide, JoinStationRef, JoinTie, PipelineJoin } from '../../../api/hooks.ts';
import Button from '../../Button.tsx';
import { EMPTY_JOIN_REQUEST } from './joinRequest.ts';
import { MAX_STATIONS_OF_A_TIE, MAX_TIES } from './joinForm.ts';
import StationField from './StationField.tsx';

const EMPTY_EQUATE: JoinTie = {
  kind: 'equate',
  stations: [
    { side: 'new', name: '' },
    { side: 'project', name: '' },
  ],
};

export interface TieListProps {
  join: PipelineJoin;
  request: JoinRequest | null;
  onChange: (next: JoinRequest, typing?: boolean) => void;
  /** The tie a station pressed in the model goes into. */
  atHand: number;
  onAtHand: (index: number) => void;
  /** What is wrong at a field, from the form or from the last check. */
  errorAt: (field: string) => string | undefined;
  proposals: Partial<Record<JoinSide, { text: string }>>;
  onChosen: (side: JoinSide, name: string) => void;
  extra: (side: JoinSide, name: string) => ReactNode;
}

/**
 * Every tie of a join, in the order they are written: stations that are one point, or a station
 * whose coordinates are known.
 */
export default function TieList({ join, request, onChange, atHand, onAtHand, errorAt, proposals, onChosen, extra }: TieListProps) {
  const { t } = useTranslation();
  const { token } = theme.useToken();
  const base = request ?? EMPTY_JOIN_REQUEST;
  const ties = base.ties ?? [];
  const write = (next: JoinTie[], typing = false) => onChange({ ...base, ties: next }, typing);
  const replace = (index: number, tie: JoinTie, typing = false) => write(ties.map((each, at) => (at === index ? tie : each)), typing);
  const move = (index: number, by: number) => {
    const next = [...ties];
    [next[index], next[index + by]] = [next[index + by]!, next[index]!];
    write(next);
    onAtHand(index + by);
  };
  const systems = [...new Set([...(join.reading?.projectSystems ?? []), ...(join.reading?.newSystems ?? [])])];

  return (
    <Flex vertical gap={12} data-testid="join-ties">
      {ties.map((tie, index) => {
        const n = index + 1;
        const wrong = errorAt(`ties[${index}]`);
        return (
          <Flex
            key={index}
            vertical
            gap={8}
            role="group"
            aria-label={t('pipelineJoin.full.tie', { n })}
            onFocusCapture={() => onAtHand(index)}
            style={{ border: `1px solid ${index === atHand && ties.length > 1 ? token.colorPrimary : token.colorBorder}`, borderRadius: token.borderRadius, padding: 12 }}
            data-testid={`join-tie-${index}`}
          >
            <Flex gap={8} align="center" wrap>
              <Typography.Text strong>{t('pipelineJoin.full.tie', { n })}</Typography.Text>
              <Segmented
                size="small"
                aria-label={t('pipelineJoin.full.tie', { n })}
                value={tie.kind}
                onChange={(kind) => replace(index, kind === 'fix' ? fixOf(tie, systems[0] ?? '') : equateFrom(tie))}
                options={[
                  { value: 'equate', label: t('pipelineJoin.full.samePoint') },
                  { value: 'fix', label: t('pipelineJoin.full.fixedPoint') },
                ]}
              />
              {index === atHand && ties.length > 1 && <Tag color="blue">{t('pipelineJoin.full.tieAtHand')}</Tag>}
              <Flex gap={4} style={{ marginInlineStart: 'auto' }}>
                <Button size="small" icon={<ArrowUpOutlined />} aria-label={t('pipelineJoin.full.tieUp', { n })} disabled={index === 0} onClick={() => move(index, -1)} />
                <Button
                  size="small"
                  icon={<ArrowDownOutlined />}
                  aria-label={t('pipelineJoin.full.tieDown', { n })}
                  disabled={index === ties.length - 1}
                  onClick={() => move(index, 1)}
                />
                <Button
                  size="small"
                  danger
                  icon={<DeleteOutlined />}
                  aria-label={t('pipelineJoin.full.removeTie', { n })}
                  onClick={() => {
                    write(ties.filter((_, at) => at !== index));
                    onAtHand(0);
                  }}
                />
              </Flex>
            </Flex>
            <Typography.Text type="secondary">{t(tie.kind === 'fix' ? 'pipelineJoin.full.fixedPointHint' : 'pipelineJoin.full.samePointHint')}</Typography.Text>
            {tie.kind === 'fix' ? (
              <FixedPoint
                join={join}
                tie={tie}
                index={index}
                systems={systems}
                onChange={(next, typing) => replace(index, next, typing)}
                errorAt={errorAt}
                proposal={index === atHand ? proposals.new : undefined}
                onChosen={onChosen}
                extra={extra}
              />
            ) : (
              <SamePoint
                join={join}
                tie={tie}
                index={index}
                onChange={(next) => replace(index, next)}
                proposals={index === atHand ? proposals : {}}
                onChosen={onChosen}
                extra={extra}
              />
            )}
            {(errorAt(`ties[${index}].stations`) ?? wrong) && (
              <Typography.Text type="danger" data-testid={`join-tie-${index}-error`}>
                {errorAt(`ties[${index}].stations`) ?? wrong}
              </Typography.Text>
            )}
          </Flex>
        );
      })}
      {errorAt('ties') && <Typography.Text type="danger">{errorAt('ties')}</Typography.Text>}
      <div>
        <Button
          disabled={ties.length >= MAX_TIES}
          onClick={() => {
            write([...ties, EMPTY_EQUATE]);
            onAtHand(ties.length);
          }}
          data-testid="join-add-tie"
        >
          {t('pipelineJoin.full.addTie')}
        </Button>
      </div>
    </Flex>
  );
}

/** A tie turned into a fixed point keeps its station of the new survey, and the other way round. */
const fixOf = (tie: JoinTie, cs: string): JoinTie => ({
  kind: 'fix',
  station: tie.stations?.find((station) => station.side === 'new') ?? { side: 'new', name: '' },
  cs,
  x: '',
  y: '',
  z: '',
});

const equateFrom = (tie: JoinTie): JoinTie => ({ kind: 'equate', stations: [tie.station ?? { side: 'new', name: '' }, { side: 'project', name: '' }] });

function SamePoint({
  join,
  tie,
  index,
  onChange,
  proposals,
  onChosen,
  extra,
}: Pick<TieListProps, 'join' | 'proposals' | 'onChosen' | 'extra'> & { tie: JoinTie; index: number; onChange: (tie: JoinTie) => void }) {
  const { t } = useTranslation();
  const stations = tie.stations ?? [];
  const write = (next: JoinStationRef[]) => onChange({ ...tie, stations: next });
  const firstOf = (side: JoinSide) => stations.findIndex((station) => station.side === side);
  const removal = (name: string) => (name === '' ? t('pipelineJoin.full.removeEmptyStation') : t('pipelineJoin.full.removeStation', { name }));
  const add = (side: JoinSide) => (
    <Button size="small" disabled={stations.length >= MAX_STATIONS_OF_A_TIE} onClick={() => write([...stations, { side, name: '' }])} data-testid={`join-tie-${index}-add-${side}`}>
      {t(side === 'new' ? 'pipelineJoin.full.addNew' : 'pipelineJoin.full.addProject')}
    </Button>
  );
  return (
    <>
      <Flex gap={16} wrap>
        {stations.map((station, at) => {
          const side: JoinSide = station.side === 'new' ? 'new' : 'project';
          // One of each survey stays; only what was added to them can be taken out.
          const spare = stations.filter((other) => other.side === station.side).length > 1;
          return (
            <Flex key={at} vertical gap={4} style={{ flex: '1 1 260px', minWidth: 0 }}>
              <StationField
                join={join}
                side={side}
                label={t(side === 'new' ? 'pipelineJoin.stationNew' : 'pipelineJoin.stationProject')}
                value={station.name}
                onChange={(name) => {
                  write(stations.map((other, position) => (position === at ? { ...other, name } : other)));
                  if (name !== '') {
                    onChosen(side, name);
                  }
                }}
                proposal={firstOf(side) === at ? proposals[side] : undefined}
                testId={`join-tie-${index}-station-${at}`}
              />
              <Flex gap={4} wrap>
                {station.name !== '' && extra(side, station.name)}
                {spare && (
                  <Button size="small" icon={<CloseOutlined />} onClick={() => write(stations.filter((_, position) => position !== at))}>
                    {removal(station.name)}
                  </Button>
                )}
              </Flex>
            </Flex>
          );
        })}
      </Flex>
      <Flex gap={8} wrap>
        {add('new')}
        {add('project')}
      </Flex>
    </>
  );
}

function FixedPoint({
  join,
  tie,
  index,
  systems,
  onChange,
  errorAt,
  proposal,
  onChosen,
  extra,
}: Pick<TieListProps, 'join' | 'errorAt' | 'onChosen' | 'extra'> & {
  tie: JoinTie;
  index: number;
  systems: string[];
  onChange: (tie: JoinTie, typing?: boolean) => void;
  proposal?: { text: string };
}) {
  const { t } = useTranslation();
  const field = `ties[${index}]`;
  const name = tie.station?.name ?? '';
  const number = (axis: 'x' | 'y' | 'z', label: string) => (
    <TextField
      label={label}
      value={tie[axis] ?? ''}
      onChange={(text) => onChange({ ...tie, [axis]: text }, true)}
      // Nothing typed yet is said by the line under the form, not by three red fields at once.
      error={tie[axis] ? errorAt(`${field}.${axis}`) : undefined}
      numeric
      testId={`join-tie-${index}-${axis}`}
    />
  );
  return (
    <div style={{ display: 'grid', gap: 16, gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 220px), 1fr))' }}>
      <Flex vertical gap={4} style={{ minWidth: 0 }}>
        <StationField
          join={join}
          side="new"
          label={t('pipelineJoin.stationNew')}
          value={name}
          onChange={(next) => {
            onChange({ ...tie, station: { side: 'new', name: next } });
            if (next !== '') {
              onChosen('new', next);
            }
          }}
          proposal={proposal}
          testId={`join-tie-${index}-station-0`}
        />
        {name !== '' && <div>{extra('new', name)}</div>}
      </Flex>
      <SystemField
        label={t('pipelineJoin.full.cs')}
        hint={t('pipelineJoin.full.csHint')}
        value={tie.cs ?? ''}
        systems={systems}
        onChange={(cs) => onChange({ ...tie, cs }, true)}
        error={tie.cs ? errorAt(`${field}.cs`) : undefined}
        testId={`join-tie-${index}-cs`}
      />
      {number('x', t('pipelineJoin.full.x'))}
      {number('y', t('pipelineJoin.full.y'))}
      {number('z', t('pipelineJoin.full.z'))}
    </div>
  );
}

/** A line of text with its label, one line on what it does, and what is wrong with it. */
export function TextField({
  label,
  hint,
  value,
  onChange,
  error,
  numeric = false,
  maxLength,
  testId,
}: {
  label: string;
  hint?: string;
  value: string;
  onChange: (text: string) => void;
  error?: string;
  numeric?: boolean;
  maxLength?: number;
  testId: string;
}) {
  const id = useId();
  return (
    <LabelledField id={id} label={label} hint={hint} error={error}>
      <Input
        id={id}
        value={value}
        onChange={(event) => onChange(event.target.value)}
        status={error ? 'error' : undefined}
        aria-describedby={`${id}-hint ${id}-error`}
        inputMode={numeric ? 'decimal' : undefined}
        maxLength={maxLength}
        autoComplete="off"
        data-testid={testId}
      />
    </LabelledField>
  );
}

/** A coordinate system by the name Therion knows it: one of those already in the files, or typed. */
export function SystemField({
  label,
  hint,
  value,
  systems,
  onChange,
  error,
  testId,
}: {
  label: string;
  hint?: string;
  value: string;
  systems: string[];
  onChange: (text: string) => void;
  error?: string;
  testId: string;
}) {
  const id = useId();
  return (
    <LabelledField id={id} label={label} hint={hint} error={error}>
      <AutoComplete
        id={id}
        value={value}
        onChange={(text: string | undefined) => onChange((text ?? '').trim())}
        options={systems.map((system) => ({ value: system }))}
        status={error ? 'error' : undefined}
        aria-describedby={`${id}-hint ${id}-error`}
        data-testid={testId}
      />
    </LabelledField>
  );
}

function LabelledField({ id, label, hint, error, children }: { id: string; label: string; hint?: string; error?: string; children: ReactNode }) {
  return (
    <Flex vertical gap={4} style={{ minWidth: 0 }}>
      <label htmlFor={id}>{label}</label>
      {children}
      {hint && (
        <Typography.Text type="secondary" id={`${id}-hint`}>
          {hint}
        </Typography.Text>
      )}
      {error && (
        <Typography.Text type="danger" id={`${id}-error`}>
          {error}
        </Typography.Text>
      )}
    </Flex>
  );
}
