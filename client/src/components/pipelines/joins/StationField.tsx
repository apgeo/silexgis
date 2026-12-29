// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useId, useRef, useState, type UIEvent } from 'react';
import { Flex, Select, Spin, Tag, Typography, type RefSelectProps } from 'antd';
import { useTranslation } from 'react-i18next';
import { joinReadingKey, useJoinStations, type JoinSide, type PipelineJoin, type PipelineJoinStation } from '../../../api/hooks.ts';
import { useDebouncedValue } from '../../../hooks/useDebouncedValue.ts';
import { FONT_SIZE } from '../../../theme.ts';

/** The value of the last row, which brings more rows. No station has a space in its name. */
const MORE = 'more stations';

/** How close to the end of the list a scroll brings more rows, in pixels. */
const NEAR_END_PX = 60;

export interface StationFieldProps {
  join: Pick<PipelineJoin, 'id' | 'commit' | 'reading'>;
  side: JoinSide;
  label: string;
  /** The chosen station's name; empty when none is chosen. */
  value: string;
  onChange: (name: string) => void;
  disabled?: boolean;
  error?: string;
  testId: string;
  /** A text to search for, put into the open field each time a new object is given. */
  proposal?: { text: string } | null;
}

/**
 * Chooses a station of one of the two surveys from the server's list: type a part of its name, move
 * with the arrows, take it with Enter. The suggested ones come first and say why.
 *
 * This field does the whole job by itself. The model beside it only fills it in, so nobody needs a
 * mouse or a machine that draws in 3D. The list comes fifty rows at a time; the next ones come by
 * scrolling to the end or by choosing the last row, which the arrows reach as well.
 */
export default function StationField({ join, side, label, value, onChange, disabled, error, testId, proposal }: StationFieldProps) {
  const { t } = useTranslation();
  const id = useId();
  const select = useRef<RefSelectProps>(null);
  const [open, setOpen] = useState(false);
  // The list closes itself a moment after any row is chosen. The row that brings more is not a choice.
  const staysOpen = useRef(false);
  const [search, setSearch] = useState('');
  const [announced, setAnnounced] = useState('');
  const typed = search.trim();
  const q = useDebouncedValue(typed, 250);
  const stations = useJoinStations(join.id, side, q, joinReadingKey(join), open);
  // The server is asked a moment after the last letter. Until it answers, the rows it gave before are narrowed
  // here, so that Enter pressed quickly never takes a row that has nothing to do with what was typed.
  const settled = typed === q && !stations.isPlaceholderData;
  const rows = (stations.data?.pages.flatMap((page) => page.items) ?? []).filter((station) => settled || holds(station, typed));
  const total = stations.data?.pages.at(-1)?.total ?? 0;

  useEffect(() => {
    if (proposal) {
      setSearch(proposal.text);
      setOpen(true);
      select.current?.focus();
    }
  }, [proposal]);

  const more = () => {
    if (stations.hasNextPage && !stations.isFetchingNextPage) {
      void stations.fetchNextPage();
    }
  };

  const choose = (name: string | undefined) => {
    if (name === MORE) {
      staysOpen.current = true;
      more();
      return;
    }
    onChange(name ?? '');
    setAnnounced(name ? t('pipelineJoin.stationChosen', { label, name }) : '');
    setSearch('');
    setOpen(false);
  };

  return (
    <Flex vertical gap={4} style={{ flex: '1 1 260px', minWidth: 0 }}>
      <label htmlFor={id}>{label}</label>
      <Select<string, { value: string; label: string; station?: PipelineJoinStation }>
        ref={select}
        id={id}
        data-testid={testId}
        showSearch
        filterOption={false}
        searchValue={search}
        onSearch={setSearch}
        value={value || undefined}
        onChange={choose}
        open={open}
        onOpenChange={(next) => {
          if (!next && staysOpen.current) {
            staysOpen.current = false;
            return;
          }
          setOpen(next);
          if (!next) {
            setSearch('');
          }
        }}
        allowClear
        disabled={disabled}
        status={error ? 'error' : undefined}
        aria-describedby={error ? `${id}-error` : undefined}
        placeholder={t('pipelineJoin.stationPlaceholder')}
        loading={stations.isFetching}
        notFoundContent={
          stations.isPending || !settled ? (
            <Spin size="small" />
          ) : (
            t(stations.isError ? 'pipelineJoin.stationsFailed' : 'pipelineJoin.stationsNone')
          )
        }
        onPopupScroll={(event: UIEvent<HTMLDivElement>) => {
          const list = event.currentTarget;
          if (list.scrollHeight - list.scrollTop - list.clientHeight < NEAR_END_PX) {
            more();
          }
        }}
        options={[
          ...rows.map((station) => ({ value: station.name, label: station.name, station })),
          ...(settled && stations.hasNextPage ? [{ value: MORE, label: t('pipelineJoin.stationsMore', { shown: rows.length, total }) }] : []),
        ]}
        optionRender={({ data, label: text }) => (data.station ? <StationRow station={data.station} /> : text)}
        style={{ width: '100%' }}
      />
      {error && (
        <Typography.Text type="danger" id={`${id}-error`} data-testid={`${testId}-error`}>
          {error}
        </Typography.Text>
      )}
      <div className="visually-hidden" role="status" aria-live="polite" data-testid={`${testId}-announced`}>
        {announced}
      </div>
    </Flex>
  );
}

const holds = (station: PipelineJoinStation, text: string) =>
  [station.name, station.path].some((name) => name.toLowerCase().includes(text.toLowerCase()));

function StationRow({ station }: { station: PipelineJoinStation }) {
  const { t } = useTranslation();
  return (
    <Flex vertical>
      <Flex gap={8} align="center" wrap>
        <Typography.Text style={{ overflowWrap: 'anywhere' }}>{station.name}</Typography.Text>
        {station.hint && <Tag color="blue">{t(`pipelineJoin.hints.${station.hint}`)}</Tag>}
      </Flex>
      <Typography.Text type="secondary" style={{ fontSize: FONT_SIZE.sm, whiteSpace: 'normal', overflowWrap: 'anywhere' }}>
        {station.survey === ''
          ? t('pipelineJoin.stationAtTop', { file: station.file })
          : t('pipelineJoin.stationAt', { survey: station.survey, file: station.file })}
      </Typography.Text>
    </Flex>
  );
}
