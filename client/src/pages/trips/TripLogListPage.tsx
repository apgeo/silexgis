// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import {
  BarChartOutlined,
  DeleteOutlined,
  DownOutlined,
  DownloadOutlined,
  EnvironmentOutlined,
  PlusOutlined,
  ScheduleOutlined,
} from '@ant-design/icons';
import { App, Dropdown, Empty, Flex, Input, Space, Table, Tag, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import { labelledPaginationItems } from '../../components/paginationLabels.ts';
import type { SorterResult, TablePaginationConfig } from 'antd/es/table/interface';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate } from 'react-router-dom';
import { RowLink } from '../../components/RowOpeners.tsx';
import {
  useCan,
  useCreateDoor,
  useTripLogFacets,
  useTripLogGrouping,
  useTripLogs,
  useTripTypes,
  type TripLogInfo,
} from '../../api/hooks.ts';
import { downloadFile, tripLogExportUrl } from '../../api/download.ts';
import ConfigureLink from '../../components/ConfigureLink.tsx';
import { useAddressState } from '../../hooks/useAddressState.ts';
import { useDebouncedValue } from '../../hooks/useDebouncedValue.ts';
import TripStateTag from '../../components/trips/TripStateTag.tsx';
import TripReadinessTag from '../../components/trips/TripReadinessTag.tsx';
import TripFacetPanel from '../../components/trips/TripFacetPanel.tsx';
import TripGroupingPanel from '../../components/trips/TripGroupingPanel.tsx';
import { countPeople } from '../../components/trips/roster.ts';
import { formatTripDates } from '../../components/trips/tripDates.ts';
import { tripTypeLabelOf } from '../../components/trips/tripTypes.ts';
import DroppedWindowNotice from './DroppedWindowNotice.tsx';
import TripFormModal, { type TripCreationIntent } from './TripFormModal.tsx';
import {
  DefaultTripPageSize,
  NoGrouping,
  clearedTripListFilter,
  isTripListNarrowed,
  readTripListFilter,
  tripListFoldedCount,
  tripFacetQuery,
  tripGroupingQuery,
  tripListQuery,
  tripMapSearch,
  writeTripListFilter,
  type TripListFilter,
} from './tripListFilter.ts';
import PhoneFilterFold from '../../components/filters/PhoneFilterFold.tsx';
import PhoneMoreMenu from '../../components/PhoneMoreMenu.tsx';

/** The order the server puts the listing in when nothing is asked for. */
const DefaultSort = '-date';

export default function TripLogListPage() {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();

  // The address is the filter, not a copy of it: a narrowed listing is a link somebody can paste,
  // reload, open in a second tab or walk back to, and all four have to show the same rows.
  const [filter, change] = useAddressState(readTripListFilter, writeTripListFilter);

  /**
   * A narrowing. It is a view somebody chose and is worth a history entry; a keystroke on the way
   * to one is not, and neither is turning a page, which says where the reader is standing rather
   * than what they asked to see. Any narrowing returns to the first page: staying on page four of
   * a listing that now has one is an empty table nobody asked for, and it reads as a filter that
   * found nothing.
   */
  const narrow = (next: Partial<TripListFilter>, replace = false) =>
    change({ ...next, page: 1 }, replace);

  // The box types faster than the address should change, so what is typed is held here and the
  // settled word is written into the address. The ref is what keeps the two honest in both
  // directions: without it, arriving on a link or walking back to one would leave the box showing
  // the word somebody last typed rather than the word the listing is actually narrowed by.
  const [searchInput, setSearchInput] = useState(filter.search);
  const debouncedSearch = useDebouncedValue(searchInput);
  const writtenSearch = useRef(filter.search);
  useEffect(() => {
    if (debouncedSearch === writtenSearch.current) {
      return;
    }
    writtenSearch.current = debouncedSearch;
    narrow({ search: debouncedSearch }, true);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `narrow` is made anew on every render; this answers the settled word alone, and the ref keeps it from writing that word twice
  }, [debouncedSearch]);
  useEffect(() => {
    if (filter.search !== writtenSearch.current) {
      writtenSearch.current = filter.search;
      setSearchInput(filter.search);
    }
  }, [filter.search]);

  const { data, isFetching, isError, isPlaceholderData } = useTripLogs(tripListQuery(filter));
  // The counts are asked for over the same narrowings the page is, minus the three that change no
  // count — so the number beside an option and the rows that option produces cannot drift apart.
  const { data: facets, isPlaceholderData: facetsAreEarlier } = useTripLogFacets(tripFacetQuery(filter));
  const { data: tripTypes } = useTripTypes();
  // Asked for only while a shape is wanted: a listing nobody has grouped fetches no slices.
  const { data: grouping } = useTripLogGrouping(
    tripGroupingQuery(filter),
    filter.groupBy !== NoGrouping,
  );

  // The dashboard's "new trip" action routes here asking for the form to be open on arrival.
  // Which door the form is open on, or null while it is closed: the same form files a report or
  // opens a plan, and the dashboard's action means a report, as it always did.
  const location = useLocation();
  const [creating, setCreating] = useState<TripCreationIntent | null>(
    (location.state as { create?: boolean } | null)?.create ? 'report' : null,
  );
  // Router state is stored in the history entry, so it outlives the modal being closed: without
  // clearing it, going Back to this entry (or reloading it) would re-open the form unasked. The
  // address is carried across unchanged — it holds the filter, and dropping it here would clear
  // whatever narrowing the reader arrived with.
  useEffect(() => {
    if ((location.state as { create?: boolean } | null)?.create) {
      navigate(
        { pathname: location.pathname, search: location.search },
        { replace: true, state: null },
      );
    }
  }, [location.pathname, location.search, location.state, navigate]);

  // Whether the create control is offered. Asked of the door rather than of the domain-level
  // right, which is the narrower question: somebody whose only right to record trips is their
  // caving group's holds no create over trips as such, and the server still accepts a trip of
  // theirs that belongs to the group — through either door, which is why both are offered. The
  // form behind them reads the same answer and binds the trip accordingly.
  const { canCreate } = useCreateDoor('tripLogs');
  // Whoever may delete trips, and whoever may create them: a trip's author may delete it by
  // owning it, whether or not their account holds the right over anybody else's. The create
  // half is the door's answer for the same reason the create control's is — somebody who
  // records trips only for their caving group owns those trips, and may have deleted one.
  const mayDelete = useCan('tripLogs', 'delete');
  const canRestore = canCreate || mayDelete;
  // Write, not read: every account may read the vocabularies, so a read check would offer these
  // to everyone. Authoring one decides what every trip under it may say.
  const canWriteTaxonomies = useCan('taxonomies', 'write');

  const sort = filter.sort ?? DefaultSort;
  const orderOf = (key: string) =>
    sort === key ? ('ascend' as const) : sort === `-${key}` ? ('descend' as const) : null;

  /**
   * Paging and ordering are both the server's answer to a new request, never a rearrangement of
   * the rows it already handed back: re-sorting a page would reorder that page, which is a
   * different and wrong answer as soon as there is more than one.
   */
  const onTableChange = (
    pagination: TablePaginationConfig,
    _filters: unknown,
    sorter: SorterResult<TripLogInfo> | SorterResult<TripLogInfo>[],
  ) => {
    const chosen = Array.isArray(sorter) ? sorter[0] : sorter;
    const key = chosen?.columnKey as string | undefined;
    const word = key && chosen?.order ? `${chosen.order === 'descend' ? '-' : ''}${key}` : undefined;
    change(
      {
        page: pagination.current ?? 1,
        pageSize: pagination.pageSize ?? DefaultTripPageSize,
        sort: word === DefaultSort ? undefined : word,
      },
      true,
    );
  };

  /**
   * The file is the filter and not the page: the server takes the whole narrowed set, so what
   * lands in the spreadsheet is what the count above the table says and not the fifty rows
   * somebody happens to be looking at. It goes through the download helper rather than a plain
   * link because the route needs the caller's token and a link cannot carry one.
   */
  const onExport = () => {
    downloadFile(tripLogExportUrl({ ...tripListQuery(filter) })).catch(() =>
      message.error(t('common.saveFailed')),
    );
  };

  const narrowed = isTripListNarrowed(filter);

  // The two answers arrive separately, and each keeps its last one on screen while the next is
  // fetched. So the fraction is printed only when the counts are this filter's own; until then, or
  // where they could not be had, the page's own total stands alone, because it says how many trips
  // match and nothing about how many there are; and before either has answered this filter the line
  // says it is counting rather than printing a number that belongs to the filter before.
  const countLine =
    facets !== undefined && !facetsAreEarlier
      ? t('trips.filters.showing', { matching: facets.matching, overall: facets.overall })
      : data !== undefined && !isPlaceholderData
        ? t('trips.filters.matching', { count: data.totalItems })
        : isError
          ? null
          : t('trips.filters.counting');
  const reset = () => change(clearedTripListFilter);

  const emptyText = isError
    ? t('trips.listFailed')
    : narrowed
      ? t('trips.emptyFiltered')
      : t('trips.empty');

  // A column every row on the page leaves empty is width taken from the ones that say something.
  // While nothing has been read yet, every column is drawn, so the header does not jump twice.
  const rows = data?.items ?? [];
  const anyReadiness = rows.length === 0 || rows.some((trip) => !!trip.checklistReadiness);
  const anyLocation = rows.length === 0 || rows.some((trip) => !!trip.locationText?.trim());

  return (
    <div style={{ padding: 24 }}>
      <Flex justify="space-between" align="center" gap={8} wrap style={{ marginBottom: 16 }}>
        <Typography.Title level={1} className="page-title-3" style={{ margin: 0 }}>
          {t('trips.title')}
        </Typography.Title>
        <Flex gap={8} wrap align="center">
          {/* Offered to everybody, and not gated on anything: the list it opens is worked out
              from whoever is reading it, so it is never a door onto somebody else's trips —
              an account on none of them is shown that, which is a useful answer. */}
          <PhoneMoreMenu
            data-testid="trip-list-more"
            items={[
              { key: 'mine', label: t('trips.mine.link'), onClick: () => navigate('/trip-logs/mine') },
              ...(canRestore
                ? [{
                    key: 'deleted',
                    icon: <DeleteOutlined />,
                    label: t('trips.deleted.link'),
                    onClick: () => navigate('/trip-logs/deleted'),
                  }]
                : []),
              {
                key: 'map',
                icon: <EnvironmentOutlined />,
                label: t('trips.filters.showOnMap'),
                onClick: () => navigate({ pathname: '/map', search: tripMapSearch(filter) }),
              },
              {
                key: 'insights',
                icon: <BarChartOutlined />,
                label: t('tripStats.open'),
                onClick: () =>
                  navigate({ pathname: '/trip-logs/stats', search: writeTripListFilter(filter).toString() }),
              },
              { key: 'export', icon: <DownloadOutlined />, label: t('common.export'), onClick: onExport },
            ]}
          >
          <Button onClick={() => navigate('/trip-logs/mine')}>{t('trips.mine.link')}</Button>
          {/* Where a deleted trip is put back from, offered to whoever could have deleted one.
              The page itself is answered row by row from what its reader may restore, so this
              only decides whether the door is worth showing. */}
          {canRestore && (
            <Button
              icon={<DeleteOutlined />}
              data-testid="trip-list-deleted"
              onClick={() => navigate('/trip-logs/deleted')}
            >
              {t('trips.deleted.link')}
            </Button>
          )}
          {/* The narrowing travels; where the reader was standing in the list does not, because
              a map has no page four. */}
          <Button
            icon={<EnvironmentOutlined />}
            data-testid="trip-list-show-on-map"
            onClick={() => navigate({ pathname: '/map', search: tripMapSearch(filter) })}
          >
            {t('trips.filters.showOnMap')}
          </Button>
          {/* The same narrowing, totalled. Where the reader was standing in the list travels
              too, so coming back from the charts returns to the page they left. */}
          <Button
            icon={<BarChartOutlined />}
            data-testid="trip-list-insights"
            onClick={() =>
              navigate({ pathname: '/trip-logs/stats', search: writeTripListFilter(filter).toString() })
            }
          >
            {t('tripStats.open')}
          </Button>
          <Button icon={<DownloadOutlined />} data-testid="trip-list-export" onClick={onExport}>
            {t('common.export')}
          </Button>
          </PhoneMoreMenu>
          {/* What a purpose asks a report to record, what a roster row may say somebody did, and
              the layout a write-up circulates in — reached from the list they govern, not only
              from the configuration group in the rail. */}
          <ConfigureLink
            items={canWriteTaxonomies
              ? [
                  { key: 'admin/trip-types', label: t('nav.tripTypes') },
                  { key: 'admin/participant-roles', label: t('nav.participantRoles') },
                  { key: 'admin/report-templates', label: t('nav.reportTemplates') },
                ]
              : []}
          />
          {/* One home for creating a trip, with two doors behind it: the button files a report
              and the menu beside it opens a plan. A plan is the same trip through the other
              door — one form, told which door it is writing for — so the second door is an
              entry in a menu and not a second button, let alone a second page. */}
          {canCreate && (
            <Space.Compact>
              <Button type="primary" icon={<PlusOutlined />} onClick={() => setCreating('report')}>
                {t('trips.new')}
              </Button>
              <Dropdown
                trigger={['click']}
                menu={{
                  items: [
                    {
                      key: 'plan',
                      icon: <ScheduleOutlined />,
                      label: t('trips.plan.new'),
                      onClick: () => setCreating('plan'),
                    },
                  ],
                }}
              >
                <Button
                  type="primary"
                  icon={<DownOutlined />}
                  aria-label={t('trips.plan.createMenu')}
                  data-testid="trip-create-menu"
                />
              </Dropdown>
            </Space.Compact>
          )}
        </Flex>
      </Flex>
      <DroppedWindowNotice />
      <Flex gap={8} style={{ marginBottom: 12 }} wrap align="center">
        <Input.Search
          placeholder={t('trips.searchPlaceholder')}
          aria-label={t('trips.searchPlaceholder')}
          allowClear
          style={{ maxWidth: 320 }}
          value={searchInput}
          onChange={(e) => setSearchInput(e.target.value)}
        />
        <PhoneFilterFold count={tripListFoldedCount(filter)} data-testid="trip-list-filters">
          <TripFacetPanel
            filter={filter}
            facets={facets}
            tripTypes={tripTypes}
            onChange={(next) => narrow(next)}
            onReset={reset}
          />
        </PhoneFilterFold>
      </Flex>
      {/* Permanently above the table, narrowed or not, so what a filter did is never something the
          reader has to work out. Both halves are about this account — how many trips the filter
          leaves, out of how many this account may read at all — so the fraction never implies the
          filter is hiding what access is hiding. */}
      <Flex gap={8} align="center" style={{ marginBottom: 8 }}>
        {countLine !== null && (
          <Typography.Text type="secondary" data-testid="trip-list-count">
            {countLine}
          </Typography.Text>
        )}
        {/* The second reset, where the eye already is. The one in the panel is for somebody who
            went there to change something; this one is for somebody reading the count and
            wondering why it is small. */}
        {narrowed && (
          <Button type="link" size="small" data-testid="trip-list-count-reset" onClick={reset}>
            {t('trips.filters.reset')}
          </Button>
        )}
      </Flex>
      <TripGroupingPanel
        grouping={grouping}
        groupBy={filter.groupBy}
        thenBy={filter.thenBy}
        tripTypes={tripTypes}
        language={i18n.resolvedLanguage}
        onChange={(next) => change(next, true)}
      />
      <Table<TripLogInfo>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="middle"
        loading={isFetching && !data}
        dataSource={data?.items}
        onChange={onTableChange}
        locale={{
          emptyText: (
            <Empty
              data-testid="trip-list-empty"
              image={Empty.PRESENTED_IMAGE_SIMPLE}
              description={emptyText}
            />
          ),
        }}
        onRow={(record) => ({ onClick: () => navigate(`/trip-logs/${record.id}`), style: { cursor: 'pointer' } })}
        pagination={{
          current: data?.page,
          pageSize: data?.pageSize,
          total: data?.totalItems,
          showSizeChanger: true,
          itemRender: labelledPaginationItems(t),
        }}
        columns={[
          {
            title: t('trips.date'),
            key: 'date',
            width: 200,
            sorter: true,
            sortOrder: orderOf('date'),
            render: (_, trip) =>
              formatTripDates(trip.tripDate, trip.tripDateEnd, i18n.resolvedLanguage),
          },
          {
            title: t('trips.titleField'),
            key: 'title',
            dataIndex: 'title',
            sorter: true,
            sortOrder: orderOf('title'),
            render: (_, trip) => <RowLink to={`/trip-logs/${trip.id}`}>{trip.title}</RowLink>,
          },
          {
            title: t('trips.state'),
            dataIndex: 'state',
            width: 140,
            render: (value: TripLogInfo['state']) => <TripStateTag state={value} />,
          },
          {
            title: t('trips.type'),
            dataIndex: 'tripTypeId',
            width: 150,
            render: (value: TripLogInfo['tripTypeId']) => {
              const label = tripTypeLabelOf(value, tripTypes, t);
              return label ? <Tag>{label}</Tag> : null;
            },
          },
          ...(anyReadiness
            ? [
                {
                  title: t('trips.checklist'),
                  key: 'readiness',
                  width: 140,
                  render: (_: unknown, trip: TripLogInfo) => <TripReadinessTag readiness={trip.checklistReadiness} />,
                },
              ]
            : []),
          ...(anyLocation ? [{ title: t('trips.location'), dataIndex: 'locationText', width: 200 }] : []),
          {
            title: t('trips.participants'),
            key: 'participants',
            width: 120,
            align: 'right',
            render: (_, trip) => countPeople(trip.participants),
          },
          {
            // No fixed width: the longest value ("Authenticated users") was cut off at one, and
            // the table already scrolls sideways when its columns need more than the page has.
            title: t('features.visibility'),
            dataIndex: 'visibility',
            render: (value: string) => <Tag>{t(`caves.visibilityValues.${value}`)}</Tag>,
          },
        ]}
      />
      {/* Gated here rather than only on the button: the form also opens from router state, and
          that path must not hand a create form to someone the server would refuse. */}
      {canCreate && (
        <TripFormModal
          open={creating !== null}
          trip={null}
          intent={creating ?? 'report'}
          onClose={(savedId) => {
            setCreating(null);
            if (savedId) {
              navigate(`/trip-logs/${savedId}`);
            }
          }}
        />
      )}
    </div>
  );
}
