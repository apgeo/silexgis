// SPDX-License-Identifier: AGPL-3.0-or-later
import { Suspense, useMemo, type ReactNode } from 'react';
import {
  BorderOuterOutlined,
  CarOutlined,
  DatabaseOutlined,
  EnvironmentOutlined,
  FlagOutlined,
  GoldOutlined,
  NodeIndexOutlined,
  PlusOutlined,
  TableOutlined,
  UploadOutlined,
} from '@ant-design/icons';
import {
  Alert,
  App,
  Card,
  Col,
  Empty,
  Flex,
  Row,
  Skeleton,
  Statistic,
  Switch,
  Tag,
  Typography,
} from 'antd';
import Button from '../../components/Button.tsx';
import List from '../../components/List.tsx';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import {
  useCan,
  useCreateDoor,
  useDashboardSummary,
  useMapViews,
  useMe,
  useMyTripLogs,
  useWorkAreas,
  type DashboardActivityItem,
} from '../../api/hooks.ts';
import { topLevel } from '../../workareas/tree.ts';
import { featureDetailPath } from '../../components/features/featureNavigation.ts';
import TripStateTag from '../../components/trips/TripStateTag.tsx';
import { formatTripDates } from '../../components/trips/tripDates.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import ErrorBoundary from '../../components/ErrorBoundary.tsx';
import { lazyRetrying } from '../../codeLoading.ts';

// Asked for once the board is drawn: the tiles bring the chart library with them, which is more
// than the rest of this page together, and this is the page many people open the application on.
const RegistryTiles = lazyRetrying(() => import('./RegistryTiles.tsx'));

const activityIcon: Record<DashboardActivityItem['kind'], ReactNode> = {
  feature: <GoldOutlined />,
  cave: <TableOutlined />,
  caveEntrance: <EnvironmentOutlined />,
  centerline: <NodeIndexOutlined />,
  tripLog: <CarOutlined />,
  expedition: <FlagOutlined />,
};

export default function DashboardPage() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const { data: summary, isLoading, isError, refetch } = useDashboardSummary();
  const viewsRead = useMapViews();
  const { data: views } = viewsRead;
  // The list holds the reader's own views and the ones shared with them; the second kind is
  // marked, so a view somebody else can change or withdraw is not taken for one's own.
  const { data: me } = useMe();
  // Only the top of the tree here. The board is a way into a season, not the overview: the levels
  // beneath are opened on the overview, which knows how to draw and frame them.
  const workAreasRead = useWorkAreas();
  const { data: workAreas } = workAreasRead;
  const topLevelAreas = useMemo(() => topLevel(workAreas?.items ?? []), [workAreas]);
  // A panel of its own, and a request of its own, rather than a fourth source in the activity
  // feed. Two independent reasons, either of which is sufficient. The feed is ordered by when a
  // record was last touched, in every source and in the merge that combines them; what somebody
  // is going on is ordered by when it will happen, and a trip next Saturday edited a month ago
  // sorts below ten caves touched today — the one row that most needed showing is the one the
  // feed drops. And the feed's rows carry a closed set of kinds, each of which names a sort of
  // record and routes to its page; "coming up" is not a new sort of record but the same trips
  // asked a different question, so it would be a member that lies about what the set means.
  // Only five: this is a glance at the next thing, not a list, and the panel says where the
  // list is.
  const {
    data: upcoming,
    isLoading: upcomingLoading,
    isError: upcomingFailed,
  } = useMyTripLogs({ pageSize: 5 });
  // Each quick action follows its own domain: a person who may log trips but not
  // create features still gets their button.
  const canCreateFeatures = useCan('features', 'create');
  // The trip action is offered wherever the trip list would offer its create control, which is
  // wider than holding the right over trips as such: a member who may record trips only for
  // their caving group is served by the same form, which binds the trip to the group.
  const { canCreate: canCreateTrips } = useCreateDoor('tripLogs');
  const { canCreate: canImportGeofiles } = useCreateDoor('geofiles');
  const canCreate = canCreateFeatures || canCreateTrips || canImportGeofiles;
  const landingPage = useUiPrefsStore((s) => s.landingPage);
  const setLandingPage = useUiPrefsStore((s) => s.setLandingPage);

  const formatWhen = (iso: string) => new Date(iso).toLocaleString(i18n.resolvedLanguage);

  // Feed rows link where the record lives. Trip logs and camps have their own pages; everything
  // else is a feature and resolves by kind (entrances/centerlines land on their parent cave).
  // The two named kinds are answered before the fallthrough deliberately: neither is a feature,
  // so handing one to the feature resolver fails at the server and the row goes nowhere.
  const openActivity = (item: DashboardActivityItem) => {
    if (item.kind === 'tripLog') {
      navigate(`/trip-logs/${item.id}`);
      return;
    }
    if (item.kind === 'expedition') {
      navigate(`/expeditions/${item.id}`);
      return;
    }
    featureDetailPath(item.kind === 'feature' ? 'generic' : item.kind, item.id)
      .then((path) => navigate(path))
      .catch(() => message.error(t('search.openFailed')));
  };

  const tiles = [
    { key: 'caves', icon: <TableOutlined />, value: summary?.counts.caves, to: '/caves' },
    { key: 'features', icon: <GoldOutlined />, value: summary?.counts.features, to: '/features' },
    { key: 'trips', icon: <CarOutlined />, value: summary?.counts.tripLogs, to: '/trip-logs' },
    { key: 'geodata', icon: <DatabaseOutlined />, value: summary?.counts.geofiles, to: '/geodata' },
  ];

  return (
    <div style={{ padding: 24 }}>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={1} className="page-title-3" style={{ margin: 0 }}>
          {t('dashboard.title')}
        </Typography.Title>
        <Flex align="center" gap={8}>
          <Typography.Text type="secondary">{t('dashboard.openOnStart')}</Typography.Text>
          <Switch
            checked={landingPage === 'dashboard'}
            onChange={(checked) => setLandingPage(checked ? 'dashboard' : 'map')}
            aria-label={t('dashboard.openOnStart')}
          />
        </Flex>
      </Flex>

      {isError && (
        <Alert
          type="error"
          showIcon
          style={{ marginBottom: 16 }}
          title={t('dashboard.loadFailed')}
          action={
            <Button size="small" onClick={() => void refetch()}>
              {t('common.retry')}
            </Button>
          }
        />
      )}

      <Row gutter={[16, 16]} style={{ marginBottom: 16 }}>
        {tiles.map((tile) => (
          <Col key={tile.key} xs={12} sm={12} md={6}>
            <Card hoverable onClick={() => navigate(tile.to)} styles={{ body: { padding: 20 } }}>
              <Statistic
                title={t(`dashboard.counts.${tile.key}`)}
                // A dash, not a zero: while loading the skeleton covers this, so the only way
                // a count is missing here is that the summary failed — and "0" would read as
                // an empty registry rather than as an unanswered question.
                value={tile.value ?? '—'}
                prefix={tile.icon}
                loading={isLoading}
              />
            </Card>
          </Col>
        ))}
      </Row>

      <Row gutter={[16, 16]}>
        <Col xs={24} lg={14}>
          <Card title={t('dashboard.recentActivity')}>
            {isLoading ? (
              <Skeleton active paragraph={{ rows: 4 }} />
            ) : isError ? (
              // The feed is unknown, not empty — the "nothing added yet" copy below would be
              // a claim about the data that the failed request never made.
              <Empty description={t('dashboard.loadFailed')} />
            ) : summary?.recentActivity.length ? (
              <List
                dataSource={summary.recentActivity}
                renderItem={(item) => (
                  <List.Item
                    style={{ cursor: 'pointer' }}
                    onClick={() => openActivity(item)}
                  >
                    <List.Item.Meta
                      avatar={activityIcon[item.kind]}
                      title={item.name ?? t('dashboard.untitled')}
                      description={`${t(`dashboard.kind.${item.kind}`)} · ${formatWhen(item.updatedAt)}`}
                    />
                  </List.Item>
                )}
              />
            ) : (
              <Empty description={t('dashboard.noActivity')} />
            )}
          </Card>
        </Col>

        <Col xs={24} lg={10}>
          <Flex vertical gap={16}>
            <Card
              title={t('dashboard.comingUp')}
              extra={
                <Button type="link" size="small" onClick={() => navigate('/trip-logs/mine')}>
                  {t('dashboard.allMyTrips')}
                </Button>
              }
            >
              {upcomingLoading ? (
                <Skeleton active paragraph={{ rows: 3 }} />
              ) : upcomingFailed ? (
                // Unknown, not empty: "nothing coming up" is a claim about this reader's diary
                // that a request which never answered has not earned.
                <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('dashboard.comingUpFailed')} />
              ) : upcoming?.items.length ? (
                <List
                  size="small"
                  dataSource={upcoming.items}
                  renderItem={(trip) => (
                    <List.Item
                      style={{ cursor: 'pointer' }}
                      onClick={() => navigate(`/trip-logs/${trip.id}`)}
                    >
                      <List.Item.Meta
                        avatar={<CarOutlined />}
                        title={trip.title}
                        description={
                          // The state is on the row because a trip that has been called off is
                          // the one a person on it most needs to notice, and a list that showed
                          // it as an ordinary future outing would be quietly lying.
                          <Flex gap={8} align="center" wrap>
                            <span>
                              {formatTripDates(trip.tripDate, trip.tripDateEnd, i18n.resolvedLanguage)}
                            </span>
                            <TripStateTag state={trip.state} />
                          </Flex>
                        }
                      />
                    </List.Item>
                  )}
                />
              ) : (
                // An account on nothing yet is the ordinary case for somebody who has just
                // joined, so the words say what would put a trip here rather than reporting an
                // absence as if something were missing.
                <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('dashboard.noComingUp')} />
              )}
            </Card>

            {canCreate && (
              <Card title={t('dashboard.quickActions')}>
                <Flex vertical gap={8} align="stretch">
                  {canCreateFeatures && (
                    <Button type="primary" icon={<PlusOutlined />} onClick={() => navigate('/caves/new')}>
                      {t('caves.newCave')}
                    </Button>
                  )}
                  {/* The trip form is a modal on the list page; the flag opens it on arrival. */}
                  {canCreateTrips && (
                    <Button
                      icon={<PlusOutlined />}
                      onClick={() => navigate('/trip-logs', { state: { create: true } })}
                    >
                      {t('trips.new')}
                    </Button>
                  )}
                  {canImportGeofiles && (
                    <Button icon={<UploadOutlined />} onClick={() => navigate('/geodata')}>
                      {t('dashboard.importFile')}
                    </Button>
                  )}
                </Flex>
              </Card>
            )}

            {/* The ground this club works, as the way into a season: the top level only, because
                this is a jumping-off board and not the overview — the overview is one click away
                and is where the levels beneath are opened. */}
            <Card
              title={t('workAreas.title')}
              extra={(
                <Button type="link" size="small" onClick={() => navigate('/work-areas')}>
                  {t('workAreas.seeAll')}
                </Button>
              )}
            >
              {topLevelAreas.length ? (
                <Flex vertical gap={8} align="stretch">
                  {topLevelAreas.map((area) => (
                    <Button
                      key={area.id}
                      icon={<BorderOuterOutlined />}
                      onClick={() => navigate(`/map?area=${encodeURIComponent(area.id)}`)}
                    >
                      {area.name ?? t('workAreas.untitled')}
                    </Button>
                  ))}
                </Flex>
              ) : workAreasRead.isError ? (
                // Unknown, not empty: a read that never answered has not said there are none.
                <ReadFailedAlert
                  isError
                  error={workAreasRead.error}
                  held={false}
                  onRetry={workAreasRead.refetch}
                  title={t('dashboard.workAreasFailed')}
                  testId="dashboard-work-areas-load-failed"
                  style={{ marginBottom: 0 }}
                />
              ) : (
                <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('workAreas.none')} />
              )}
            </Card>

            <Card title={t('dashboard.savedViews')}>
              {views?.length ? (
                <Flex vertical gap={8} align="stretch">
                  {views.map((view) => (
                    <Flex key={view.id} gap={8} align="center" data-testid={`dashboard-view-${view.id}`}>
                      <Button
                        icon={<EnvironmentOutlined />}
                        onClick={() => navigate(`/map?view=${view.id}`)}
                        style={{ flex: 1, minWidth: 0 }}
                      >
                        {view.name}
                      </Button>
                      {me && view.ownerUserId !== me.id && <Tag>{t('dashboard.sharedView')}</Tag>}
                    </Flex>
                  ))}
                </Flex>
              ) : viewsRead.isError ? (
                <ReadFailedAlert
                  isError
                  error={viewsRead.error}
                  held={false}
                  onRetry={viewsRead.refetch}
                  title={t('dashboard.viewsFailed')}
                  testId="dashboard-views-load-failed"
                  style={{ marginBottom: 0 }}
                />
              ) : (
                <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('dashboard.noViews')} />
              )}
            </Card>
          </Flex>
        </Col>
      </Row>

      {/* A boundary of their own, so that charts which cannot be downloaded or drawn cost the
          charts and not the board above them. */}
      <ErrorBoundary
        fallback={() => (
          <Alert
            type="warning"
            showIcon
            style={{ marginTop: 24 }}
            data-testid="dashboard-registry-unavailable"
            title={t('dashboard.registry.unavailable')}
          />
        )}
      >
        <Suspense fallback={<Skeleton active style={{ marginTop: 24 }} />}>
          <RegistryTiles />
        </Suspense>
      </ErrorBoundary>
    </div>
  );
}
