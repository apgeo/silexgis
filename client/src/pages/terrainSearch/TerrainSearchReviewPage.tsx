// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Alert, App, Card, Checkbox, Col, Descriptions, Flex, Popconfirm, Row, Select, Spin, Table, Tag, Tooltip, Typography } from 'antd';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router-dom';
import { ApiError } from '../../api/client.ts';
import { useCan, useCreateDoor } from '../../api/hooks/access.ts';
import { useCavingGroups } from '../../api/hooks/people.ts';
import { useTerrainDerivatives } from '../../api/hooks/terrain.ts';
import {
  useAcceptTerrainCandidates,
  useReviewTerrainCandidates,
  useTerrainCandidates,
  useTerrainSearch,
  useUndoTerrainCandidates,
  type TerrainAcceptRequest,
  type TerrainCandidate,
  type TerrainSearchInfo,
} from '../../api/hooks/terrainSearch.ts';
import Button from '../../components/Button.tsx';
import { formatFigure } from '../../i18n/numberFormat.ts';
import CandidateReviewMap from './CandidateReviewMap.tsx';
import {
  listedCandidates,
  neighbour,
  nextUndecided,
  reviewActionOf,
  type CandidateFilter,
  type CandidateOrder,
  type ReviewAction,
} from './candidateReview.ts';
import { decisionFailureText, searchFailureText } from './terrainSearchWords.ts';

const PAGE_SIZE = 20;
const STATE_TAG = { new: 'orange', accepted: 'success', rejected: 'default', unsure: 'purple' } as const;
const FILTERS: CandidateFilter[] = ['all', 'new', 'unsure', 'accepted', 'rejected', 'unrecorded'];
const VISIBILITIES = ['private', 'cavingGroup', 'authenticated', 'public'] as const;

/** A length or an area with as many figures as the ground it was read from can carry. */
function figure(value: number | null | undefined, language: string): string {
  const decimals = value !== null && value !== undefined && Math.abs(value) < 100 ? 1 : 0;
  return formatFigure(value, language, decimals, decimals);
}

/** A part of the score as the per cent it stands at. */
function percent(part: number | null): number {
  return Math.round((part ?? 0) * 100);
}

/**
 * Going through what a search found: the list, the map beside it, and one key for each decision.
 *
 * Accepting makes an ordinary feature at once, with what the panel above the list says it should be
 * given, and undoing deletes it again; both are the server's to carry out. A candidate where the
 * reader can already see a sinkhole or an entrance recorded is marked so. One that is not marked may
 * still have one there that this reader may not place, and the page cannot know it.
 */
export default function TerrainSearchReviewPage() {
  const { id = '' } = useParams();
  const { t } = useTranslation();
  const mayReadTerrain = useCan('terrain', 'read');
  const { data: search, isLoading, isError } = useTerrainSearch(id, mayReadTerrain);
  const { data: list, isError: listFailed } = useTerrainCandidates(id, search?.status === 'ready' && !search.areaDeleted);

  return (
    <div style={{ padding: 24 }} data-testid="terrain-review-page">
      <Link to="/terrain-searches">{t('terrainSearch.back')}</Link>
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 8 }}>
        {search
          ? t('terrainSearch.reviewTitle', {
              kind: t(`terrainSearch.kinds.${search.kind}`),
              area: search.areaDeleted ? t('terrainSearch.areaDeletedTag') : search.areaName ?? t('terrainSearch.unnamedArea'),
            })
          : t('terrainSearch.title')}
      </Typography.Title>
      {!mayReadTerrain ? (
        <Alert type="info" showIcon title={t('terrainSearch.needsTerrain')} />
      ) : isError || listFailed ? (
        <Alert type="error" showIcon data-testid="terrain-review-missing" title={t('terrainSearch.notFound')} />
      ) : search?.areaDeleted ? (
        <Alert type="info" showIcon data-testid="terrain-review-area-deleted" title={t('terrainSearch.areaDeleted')} />
      ) : search?.status === 'failed' ? (
        <Alert type="error" showIcon title={searchFailureText(t, search.errorCode)} />
      ) : isLoading || !search || !list ? (
        <Flex align="center" gap={8}>
          <Spin size="small" />
          {search && search.status !== 'ready' && t(`terrainSearch.statuses.${search.status}`)}
        </Flex>
      ) : (
        <Review search={search} candidates={list.candidates} recordedChecked={list.recordedChecked} within={list.recordedWithinM} />
      )}
    </div>
  );
}

function Review({
  search,
  candidates,
  recordedChecked,
  within,
}: {
  search: TerrainSearchInfo;
  candidates: TerrainCandidate[];
  recordedChecked: boolean;
  within: number;
}) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const entrances = search.kind === 'entrances';
  const { canCreate } = useCreateDoor('features');
  const { data: cavingGroups } = useCavingGroups();
  const { data: derivatives } = useTerrainDerivatives();
  const review = useReviewTerrainCandidates(search.id);
  const accept = useAcceptTerrainCandidates(search.id);
  const undo = useUndoTerrainCandidates(search.id);

  const [filter, setFilter] = useState<CandidateFilter>('all');
  const [order, setOrder] = useState<CandidateOrder>(entrances ? 'score' : 'depth');
  const [focusedId, setFocusedId] = useState<string | null>(candidates[0]?.id ?? null);
  const [page, setPage] = useState(1);
  const [given, setGiven] = useState<Omit<TerrainAcceptRequest, 'candidateIds'>>({
    visibility: 'private',
    cavingGroupId: null,
    locationProtected: false,
  });
  // Undefined until chosen: the first shaded relief there is, since a hollow shows best in one.
  const [pictureId, setPictureId] = useState<string | null | undefined>(undefined);

  const listed = useMemo(() => listedCandidates(candidates, filter, order), [candidates, filter, order]);
  const focused = candidates.find((candidate) => candidate.id === focusedId) ?? null;
  const pictures = (derivatives ?? []).filter((picture) => picture.status === 'ready');
  const picture =
    pictureId === undefined
      ? (pictures.find((candidate) => candidate.derivative === 'hillshade') ?? null)
      : (pictures.find((candidate) => candidate.id === pictureId) ?? null);
  const busy = review.isPending || accept.isPending || undo.isPending;
  const groupMissing = given.visibility === 'cavingGroup' && given.cavingGroupId === null;

  // The table turns to the page the focused candidate is on, however it came to be focused.
  const focusedAt = listed.findIndex((candidate) => candidate.id === focusedId);
  useEffect(() => {
    if (focusedAt >= 0) {
      setPage(Math.floor(focusedAt / PAGE_SIZE) + 1);
    }
  }, [focusedAt]);

  const act = useCallback(
    async (action: ReviewAction) => {
      if (action === 'next' || action === 'previous') {
        setFocusedId(neighbour(listed, focusedId, action === 'next' ? 1 : -1));
        return;
      }
      if (!focused || busy || !search.mine) {
        return;
      }
      const candidateIds = [focused.id];
      try {
        if (action === 'reopen') {
          await (focused.state === 'accepted'
            ? undo.mutateAsync(candidateIds)
            : review.mutateAsync({ candidateIds, state: 'new' }));
          return;
        }
        if (focused.state === 'accepted') {
          message.info(t('terrainSearch.undoFirst'));
          return;
        }
        if (action === 'accept') {
          if (!canCreate || groupMissing) {
            message.warning(t(canCreate ? 'terrainSearch.accept.groupMissing' : 'terrainSearch.accept.notAllowed'));
            return;
          }
          await accept.mutateAsync({ candidateIds, ...given });
        } else {
          await review.mutateAsync({ candidateIds, state: action === 'reject' ? 'rejected' : 'unsure' });
        }
        setFocusedId(nextUndecided(listed, focused.id));
      } catch (error) {
        message.error(decisionFailureText(t, error instanceof ApiError ? error.code : null));
      }
    },
    [accept, busy, canCreate, focused, focusedId, given, groupMissing, listed, message, review, search.mine, t, undo],
  );

  const latest = useRef(act);
  latest.current = act;
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      const action = reviewActionOf(event);
      if (action !== null) {
        event.preventDefault();
        void latest.current(action);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const undoAll = async () => {
    try {
      const result = await undo.mutateAsync(null);
      message.success(t('terrainSearch.undone', { count: result.changed }));
    } catch (error) {
      message.error(decisionFailureText(t, error instanceof ApiError ? error.code : null));
    }
  };

  const orders: CandidateOrder[] = entrances ? ['score', 'depth', 'area', 'length'] : ['depth', 'area', 'length'];

  return (
    <Flex vertical gap={12}>
      <Typography.Text type="secondary" data-testid="terrain-review-summary">
        {search.foundCount > candidates.length
          ? t('terrainSearch.foundCut', { shown: candidates.length, found: search.foundCount })
          : t('terrainSearch.found', { count: candidates.length })}{' '}
        {t('terrainSearch.counts', { ...search.counts })}
      </Typography.Text>
      {search.coarse && <Alert type="warning" showIcon data-testid="terrain-review-coarse" title={t('terrainSearch.coarse')} />}
      {entrances && <Alert type="info" showIcon title={t('terrainSearch.entrancesCaveat')} />}
      {!recordedChecked && <Alert type="warning" showIcon title={t('terrainSearch.recordedUnchecked')} />}
      {search.mine && (
        <Card size="small" title={t(entrances ? 'terrainSearch.accept.titleEntrances' : 'terrainSearch.accept.title')}>
          <Flex wrap gap={16} align="end">
            <label>
              <Typography.Text type="secondary">{t('features.visibility')}</Typography.Text>
              <Select
                aria-label={t('features.visibility')}
                data-testid="terrain-accept-visibility"
                style={{ width: 200, display: 'block' }}
                value={given.visibility}
                onChange={(visibility) => setGiven({ ...given, visibility })}
                options={VISIBILITIES.map((value) => ({ value, label: t(`caves.visibilityValues.${value}`) }))}
              />
            </label>
            <label>
              <Typography.Text type="secondary">{t('documents.cavingGroup')}</Typography.Text>
              <Select
                aria-label={t('documents.cavingGroup')}
                data-testid="terrain-accept-group"
                style={{ width: 220, display: 'block' }}
                allowClear
                value={given.cavingGroupId}
                onChange={(cavingGroupId: string | undefined) => setGiven({ ...given, cavingGroupId: cavingGroupId ?? null })}
                options={(cavingGroups ?? []).map((group) => ({ value: group.id, label: group.name }))}
              />
            </label>
            <Checkbox
              checked={given.locationProtected}
              data-testid="terrain-accept-protected"
              onChange={(event) => setGiven({ ...given, locationProtected: event.target.checked })}
            >
              {t('terrainSearch.accept.protected')}
            </Checkbox>
          </Flex>
          {given.locationProtected && !entrances && (
            <Typography.Text type="secondary" className="hint-text" data-testid="terrain-accept-protected-hint">
              {t('terrainSearch.accept.protectedHint')}
            </Typography.Text>
          )}
        </Card>
      )}
      <Row gutter={[16, 16]}>
        <Col xs={24} xl={13}>
          <Flex wrap gap={8} style={{ marginBottom: 8 }}>
            <Select
              aria-label={t('terrainSearch.filter')}
              data-testid="terrain-review-filter"
              style={{ width: 230 }}
              value={filter}
              onChange={setFilter}
              options={FILTERS.map((value) => ({ value, label: t(`terrainSearch.filters.${value}`) }))}
            />
            <Select
              aria-label={t('terrainSearch.order')}
              data-testid="terrain-review-order"
              style={{ width: 200 }}
              value={order}
              onChange={setOrder}
              options={orders.map((value) => ({ value, label: t(`terrainSearch.orders.${value}`) }))}
            />
            {search.mine && search.canUndo && (
              <Popconfirm
                title={t('terrainSearch.undoAllConfirm')}
                okText={t('common.ok')}
                cancelText={t('common.cancel')}
                onConfirm={() => void undoAll()}
              >
                <Button data-testid="terrain-review-undo-all">{t('terrainSearch.undoAll')}</Button>
              </Popconfirm>
            )}
          </Flex>
          <Table<TerrainCandidate>
            size="small"
            rowKey="id"
            dataSource={listed}
            scroll={{ x: 'max-content' }}
            data-testid="terrain-candidates"
            locale={{ emptyText: t('terrainSearch.noCandidates') }}
            pagination={{
              current: page,
              pageSize: PAGE_SIZE,
              onChange: setPage,
              showSizeChanger: false,
              hideOnSinglePage: true,
            }}
            rowClassName={(candidate) => (candidate.id === focusedId ? 'ant-table-row-selected' : '')}
            onRow={(candidate) => ({
              onClick: () => setFocusedId(candidate.id),
              'aria-selected': candidate.id === focusedId,
              style: { cursor: 'pointer' },
            })}
            columns={columnsOf(t, i18n.language, entrances, within)}
          />
        </Col>
        <Col xs={24} xl={11}>
          <Flex gap={8} align="center" style={{ marginBottom: 8 }}>
            <Typography.Text type="secondary">{t('terrainSearch.picture')}</Typography.Text>
            <Select
              aria-label={t('terrainSearch.picture')}
              data-testid="terrain-review-picture"
              style={{ minWidth: 220 }}
              value={picture?.id ?? ''}
              onChange={(value) => setPictureId(value === '' ? null : value)}
              options={[
                { value: '', label: t('terrainSearch.noPicture') },
                ...pictures.map((candidate) => ({ value: candidate.id, label: candidate.name })),
              ]}
            />
          </Flex>
          <CandidateReviewMap candidates={listed} focusedId={focusedId} onPick={setFocusedId} picture={picture} />
        </Col>
      </Row>
      {focused && (
        <FocusedCandidate
          candidate={focused}
          candidates={candidates}
          mine={search.mine}
          busy={busy}
          onAct={(action) => void act(action)}
          onFocus={setFocusedId}
        />
      )}
    </Flex>
  );
}

function columnsOf(t: TFunction, language: string, entrances: boolean, within: number) {
  return [
    { title: t('terrainSearch.candidate.number'), key: 'number', render: (_: unknown, c: TerrainCandidate) => c.number },
    ...(entrances
      ? [
          {
            title: t('terrainSearch.candidate.score'),
            key: 'score',
            render: (_: unknown, c: TerrainCandidate) => (
              <Tooltip
                title={t('terrainSearch.candidate.scoreParts', {
                  depth: percent(c.depthScore),
                  steepness: percent(c.steepnessScore),
                  drainage: percent(c.drainageScore),
                })}
              >
                {Math.round(c.score ?? 0)}
              </Tooltip>
            ),
          },
          {
            title: t('terrainSearch.candidate.kind'),
            key: 'kind',
            render: (_: unknown, c: TerrainCandidate) => t(`terrainSearch.candidateKinds.${c.kind}`),
          },
        ]
      : []),
    {
      title: t('terrainSearch.candidate.depth'),
      key: 'depth',
      render: (_: unknown, c: TerrainCandidate) => `${c.touchesEdge ? '≥ ' : ''}${figure(c.depthM, language)}`,
    },
    { title: t('terrainSearch.candidate.area'), key: 'area', render: (_: unknown, c: TerrainCandidate) => figure(c.areaM2, language) },
    {
      title: t('terrainSearch.candidate.axes'),
      key: 'axes',
      render: (_: unknown, c: TerrainCandidate) => `${figure(c.longAxisM, language)} × ${figure(c.shortAxisM, language)}`,
    },
    {
      title: t('terrainSearch.candidate.state'),
      key: 'state',
      render: (_: unknown, c: TerrainCandidate) => (
        <Flex gap={4} wrap>
          <Tag color={STATE_TAG[c.state]} data-testid="terrain-candidate-state">{t(`terrainSearch.states.${c.state}`)}</Tag>
          {c.recorded.length > 0 && (
            <Tooltip title={t('terrainSearch.recordedHint', { meters: within })}>
              <Tag color="blue" data-testid="terrain-candidate-recorded">{t('terrainSearch.recorded')}</Tag>
            </Tooltip>
          )}
        </Flex>
      ),
    },
  ];
}

/** Everything known of the candidate being looked at, and its decisions as buttons. */
function FocusedCandidate({
  candidate,
  candidates,
  mine,
  busy,
  onAct,
  onFocus,
}: {
  candidate: TerrainCandidate;
  candidates: readonly TerrainCandidate[];
  mine: boolean;
  busy: boolean;
  onAct: (action: ReviewAction) => void;
  onFocus: (id: string) => void;
}) {
  const { t, i18n } = useTranslation();
  const language = i18n.language;
  const parent = candidates.find((other) => other.id === candidate.parentId);
  const drop = candidate.kind === 'drop';
  const items = [
    { key: 'depth', label: t(drop ? 'terrainSearch.candidate.height' : 'terrainSearch.candidate.depth'), children: figure(candidate.depthM, language) },
    { key: 'area', label: t('terrainSearch.candidate.area'), children: figure(candidate.areaM2, language) },
    { key: 'axes', label: t('terrainSearch.candidate.axes'), children: `${figure(candidate.longAxisM, language)} × ${figure(candidate.shortAxisM, language)}` },
    { key: 'roundness', label: t('terrainSearch.candidate.roundness'), children: formatFigure(candidate.roundness, language, 2, 2) },
    ...(candidate.volumeM3 !== null
      ? [{ key: 'volume', label: t('terrainSearch.candidate.volume'), children: figure(candidate.volumeM3, language) }]
      : []),
    {
      key: 'steepness',
      label: t('terrainSearch.candidate.steepness'),
      children: `${formatFigure(candidate.steepnessDegrees, language, 0)}°`,
    },
    {
      key: 'elevation',
      label: t('terrainSearch.candidate.elevation'),
      children: `${formatFigure(candidate.floorElevationM, language, 1, 1)} – ${formatFigure(candidate.rimElevationM, language, 1, 1)}`,
    },
    ...(candidate.drainedM2 !== null
      ? [{ key: 'drained', label: t('terrainSearch.candidate.drained'), children: figure(candidate.drainedM2, language) }]
      : []),
    ...(candidate.score !== null
      ? [{
          key: 'score',
          label: t('terrainSearch.candidate.score'),
          children: `${Math.round(candidate.score)} — ${t('terrainSearch.candidate.scoreParts', {
            depth: percent(candidate.depthScore),
            steepness: percent(candidate.steepnessScore),
            drainage: percent(candidate.drainageScore),
          })}`,
        }]
      : []),
  ];

  return (
    <Card
      size="small"
      data-testid="terrain-candidate-card"
      title={t('terrainSearch.candidate.title', { number: candidate.number })}
      extra={<Typography.Text type="secondary" className="hint-text">{t('terrainSearch.keys')}</Typography.Text>}
    >
      <Descriptions size="small" column={{ xs: 1, sm: 2, lg: 4 }} items={items} />
      <Flex vertical gap={4} style={{ marginTop: 8 }}>
        {candidate.touchesEdge && <Typography.Text type="warning">{t('terrainSearch.touchesEdge')}</Typography.Text>}
        {parent && (
          <span>
            <Button type="link" size="small" style={{ paddingInline: 0 }} onClick={() => onFocus(parent.id)}>
              {t('terrainSearch.inside', { number: parent.number })}
            </Button>
          </span>
        )}
        {candidate.recorded.length > 0 && (
          <Flex gap={8} wrap data-testid="terrain-candidate-recorded-list">
            <Typography.Text>{t('terrainSearch.recordedHere')}</Typography.Text>
            {candidate.recorded.map((feature) => (
              <Link key={feature.id} to={`/features/${feature.id}`}>
                {feature.name ?? t(feature.isEntrance ? 'terrainSearch.unnamedEntrance' : 'terrainSearch.unnamedSinkhole')}
              </Link>
            ))}
          </Flex>
        )}
        {candidate.state === 'accepted' &&
          (candidate.featureId ? (
            <Link to={`/features/${candidate.featureId}`} data-testid="terrain-candidate-feature">
              {t('terrainSearch.openFeature')}
            </Link>
          ) : (
            <Typography.Text type="secondary">{t('terrainSearch.featureGone')}</Typography.Text>
          ))}
      </Flex>
      {mine && (
        <Flex gap={8} wrap style={{ marginTop: 12 }}>
          {candidate.state !== 'accepted' && (
            <>
              <Button type="primary" disabled={busy} data-testid="terrain-accept" onClick={() => onAct('accept')}>
                {t('terrainSearch.actions.accept')}
              </Button>
              <Button disabled={busy || candidate.state === 'rejected'} data-testid="terrain-reject" onClick={() => onAct('reject')}>
                {t('terrainSearch.actions.reject')}
              </Button>
              <Button disabled={busy || candidate.state === 'unsure'} data-testid="terrain-unsure" onClick={() => onAct('unsure')}>
                {t('terrainSearch.actions.unsure')}
              </Button>
            </>
          )}
          {candidate.state !== 'new' && (
            <Button disabled={busy} data-testid="terrain-reopen" onClick={() => onAct('reopen')}>
              {t(candidate.state === 'accepted' ? 'terrainSearch.actions.undo' : 'terrainSearch.actions.reopen')}
            </Button>
          )}
        </Flex>
      )}
    </Card>
  );
}
