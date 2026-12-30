// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useState } from 'react';
import { AimOutlined, ArrowLeftOutlined, ImportOutlined } from '@ant-design/icons';
import {
  Alert,
  App,
  Card,
  Checkbox,
  Flex,
  Modal,
  Select,
  Space,
  Statistic,
  Table,
  Tag,
  Tooltip,
  Typography,
} from 'antd';
import Button from '../../components/Button.tsx';
import { useTranslation } from 'react-i18next';
import { useCoordinateFormatter } from '../../hooks/useCoordinateFormat.ts';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import { useNavigate, useSearchParams } from 'react-router-dom';
import {
  useCaveTypes,
  useCavingGroups,
  useImportFromSpeologie,
  useSpeologieCaves,
  useSpeologieStatus,
  type SpeologieAction,
  type SpeologieCave,
  type SpeologieImportResult,
  type Visibility,
} from '../../api/hooks.ts';
import CataloguePlacementMap, {
  type PlacedCave,
} from '../../components/catalogue/CataloguePlacementMap.tsx';
import {
  speologieErrorMessage,
  speologieFailureReason,
  speologieImportErrorMessage,
} from '../../components/catalogue/errorMessage.ts';
import SpeologieStatusNotice from '../../components/catalogue/SpeologieStatusNotice.tsx';
import { clubOptions } from '../../components/cavingGroups/clubOptions.ts';

/** What one row of the review has been decided to be. */
interface RowDecision {
  action: SpeologieAction;
  caveTypeCode?: string;
  longitude?: number;
  latitude?: number;
}

const VISIBILITIES: Visibility[] = ['private', 'cavingGroup', 'authenticated', 'public'];

/**
 * Confirming an import from the Romanian catalogue.
 *
 * Which caves are being imported comes from the address, so this screen is reloadable and
 * linkable and there is exactly one route that means "import these" however it was reached.
 *
 * The screen's whole shape is set by one fact about the source: <b>it publishes no coordinates</b>.
 * Every other importer here starts from a position and works out what it is; this one starts from
 * a record and has no position at all. So placing a cave is offered rather than required — a
 * position invented to satisfy a form is worse than an empty field — and the consequence of
 * leaving it empty is stated on the screen instead of being discovered later on a map with
 * nothing on it.
 */
export default function SpeologieImportPage() {
  const { t } = useTranslation();
  // At phone width the list and the placement map stack instead of holding their desktop widths.
  const isMobile = useIsMobile();
  const formatPosition = useCoordinateFormatter();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const [params] = useSearchParams();

  const ids = useMemo(
    () =>
      (params.get('ids') ?? '')
        .split(',')
        .map((x) => Number.parseInt(x, 10))
        .filter((x) => Number.isInteger(x) && x > 0),
    [params],
  );

  const status = useSpeologieStatus();
  const caveTypes = useCaveTypes();
  const groups = useCavingGroups();
  const commit = useImportFromSpeologie();

  const [visibility, setVisibility] = useState<Visibility>('private');
  const [cavingGroupId, setCavingGroupId] = useState<string | null>(null);
  const [locationProtected, setLocationProtected] = useState(false);
  const [decisions, setDecisions] = useState<Record<number, RowDecision>>({});
  const [placingId, setPlacingId] = useState<number | null>(null);
  const [result, setResult] = useState<SpeologieImportResult | null>(null);

  const caves = useSpeologieCaves(ids, status.data?.configured === true);
  const loaded = caves.map((q) => q.data).filter((x): x is SpeologieCave => Boolean(x));
  // isLoading, not isPending: a read that is never sent — no key configured, or a status that could
  // not be read — stays pending for good, and would hold the table in its spinner for ever.
  const loading = caves.some((q) => q.isLoading);
  const failed = caves.find((q) => q.error)?.error;

  // A row nobody has touched proposes refreshing a cave that is already here and creating one
  // that is not. The first change to a row (a cave type, a placed or cleared position) starts from
  // that same proposal, so it never turns a refresh into a second copy of the cave.
  const proposedDecision = (cave: SpeologieCave): RowDecision => ({
    action: cave.alreadyImported ? 'update' : 'create',
  });

  const decisionOf = (cave: SpeologieCave): RowDecision => decisions[cave.id] ?? proposedDecision(cave);

  const setDecision = (cave: SpeologieCave, patch: Partial<RowDecision>) =>
    setDecisions((current) => ({
      ...current,
      [cave.id]: { ...(current[cave.id] ?? proposedDecision(cave)), ...patch },
    }));

  const placed: PlacedCave[] = loaded
    .map((cave) => ({ cave, d: decisionOf(cave) }))
    .filter((x) => x.d.longitude !== undefined && x.d.latitude !== undefined)
    .map((x) => ({
      id: x.cave.id,
      title: x.cave.title,
      longitude: x.d.longitude!,
      latitude: x.d.latitude!,
    }));

  const onCommit = async () => {
    try {
      const answer = await commit.mutateAsync({
        selection: loaded.map((c) => c.id),
        decisions: Object.fromEntries(
          loaded.map((cave) => {
            const d = decisionOf(cave);
            return [
              String(cave.id),
              {
                action: d.action,
                caveTypeCode: d.caveTypeCode ?? null,
                longitude: d.longitude ?? null,
                latitude: d.latitude ?? null,
              },
            ];
          }),
        ),
        visibility,
        cavingGroupId,
        locationProtected,
        parentId: null,
      });
      // An account under review imports nothing yet: the selection waits for a reviewer.
      if (answer.held) {
        message.info(t('importReview.held'));
      } else {
        setResult(answer);
      }
    } catch (error) {
      message.error(speologieImportErrorMessage(error, t));
    }
  };

  if (ids.length === 0) {
    // The page's own frame and title around it, so the empty case reads as this page saying
    // something rather than a bare notice against the menu.
    return (
      <Flex vertical gap={16} style={{ padding: 24 }}>
        <Typography.Title level={1} className="page-title-3" style={{ margin: 0 }}>
          {t('speologie.wizard.title')}
        </Typography.Title>
        <Alert type="info" showIcon title={t('speologie.wizard.nothingSelected')} />
        <div>
          <Button icon={<ArrowLeftOutlined />} onClick={() => void navigate('/catalogue/speologie')}>
            {t('speologie.wizard.back')}
          </Button>
        </div>
      </Flex>
    );
  }

  const columns = [
    {
      title: t('speologie.columns.name'),
      key: 'name',
      render: (_: unknown, cave: SpeologieCave) => (
        <Space orientation="vertical" size={0}>
          <Typography.Text strong>{cave.title}</Typography.Text>
          <Typography.Link href={cave.url ?? undefined} target="_blank" rel="noreferrer noopener">
            {cave.url ? t('speologie.openInPortal') : null}
          </Typography.Link>
        </Space>
      ),
    },
    {
      title: t('speologie.wizard.action'),
      key: 'action',
      width: 200,
      render: (_: unknown, cave: SpeologieCave) => (
        <Space orientation="vertical" size={2}>
          <Select<SpeologieAction>
            size="small"
            style={{ width: 160 }}
            value={decisionOf(cave).action}
            onChange={(action) => setDecision(cave, { action })}
            data-testid={`speologie-action-${cave.id}`}
            options={[
              { value: 'create', label: t('speologie.wizard.actionCreate'), disabled: cave.alreadyImported },
              { value: 'update', label: t('speologie.wizard.actionUpdate'), disabled: !cave.alreadyImported },
              { value: 'skip', label: t('speologie.wizard.actionSkip') },
            ]}
          />
          {cave.alreadyImported ? (
            <Typography.Text type="secondary" className="hint-text">
              {t('speologie.wizard.actionUpdateHint')}
            </Typography.Text>
          ) : null}
        </Space>
      ),
    },
    {
      title: t('speologie.wizard.caveType'),
      key: 'caveType',
      width: 190,
      render: (_: unknown, cave: SpeologieCave) => (
        <Select
          size="small"
          allowClear
          style={{ width: 170 }}
          value={decisionOf(cave).caveTypeCode}
          onChange={(caveTypeCode) => setDecision(cave, { caveTypeCode })}
          placeholder={t('speologie.wizard.caveTypeDerived')}
          data-testid={`speologie-cave-type-${cave.id}`}
          options={(caveTypes.data ?? []).map((x) => ({ value: x.code, label: x.name }))}
        />
      ),
    },
    {
      title: t('speologie.wizard.position'),
      key: 'position',
      width: 240,
      render: (_: unknown, cave: SpeologieCave) => {
        const d = decisionOf(cave);
        const isPlaced = d.longitude !== undefined && d.latitude !== undefined;
        return (
          <Space size={4} wrap>
            {isPlaced ? (
              <Tag color="purple">{formatPosition(d.longitude!, d.latitude!)}</Tag>
            ) : (
              <Tag>{t('speologie.wizard.unplaced')}</Tag>
            )}
            <Tooltip title={t('speologie.wizard.placing', { name: cave.title })}>
              <Button
                size="small"
                icon={<AimOutlined />}
                type={placingId === cave.id ? 'primary' : 'default'}
                onClick={() => setPlacingId(placingId === cave.id ? null : cave.id)}
                data-testid={`speologie-place-${cave.id}`}
              >
                {t('speologie.wizard.place')}
              </Button>
            </Tooltip>
            {isPlaced ? (
              <Button
                size="small"
                type="link"
                onClick={() => setDecision(cave, { longitude: undefined, latitude: undefined })}
              >
                {t('speologie.wizard.clearPosition')}
              </Button>
            ) : null}
          </Space>
        );
      },
    },
  ];

  return (
    <Flex vertical gap={16} style={{ padding: 24 }}>
      <Flex align="baseline" justify="space-between" wrap gap={8}>
        <Space orientation="vertical" size={0}>
          <Typography.Title level={1} className="page-title-3" style={{ margin: 0 }}>
            {t('speologie.wizard.title')}
          </Typography.Title>
          <Typography.Text type="secondary">
            {t('speologie.wizard.subtitle', { count: ids.length })}
          </Typography.Text>
        </Space>
        <Space>
          <Button icon={<ArrowLeftOutlined />} onClick={() => void navigate('/catalogue/speologie')}>
            {t('speologie.wizard.back')}
          </Button>
          <Button
            type="primary"
            icon={<ImportOutlined />}
            loading={commit.isPending}
            disabled={loading || loaded.length === 0}
            onClick={() => void onCommit()}
            data-testid="speologie-commit"
          >
            {commit.isPending ? t('speologie.wizard.committing') : t('speologie.wizard.commit')}
          </Button>
        </Space>
      </Flex>

      <SpeologieStatusNotice status={status} />
      {failed ? <Alert type="error" showIcon title={speologieErrorMessage(failed, t)} /> : null}

      <Alert
        type="info"
        showIcon
        title={t('speologie.wizard.noCoordinates')}
        description={t('speologie.wizard.noCoordinatesBody')}
        data-testid="speologie-no-coordinates"
      />

      <Card size="small" title={t('speologie.wizard.options')}>
        <Flex gap={16} wrap align="center">
          <Space orientation="vertical" size={2}>
            <Typography.Text type="secondary">{t('caves.visibility')}</Typography.Text>
            <Select<Visibility>
              style={{ width: 200 }}
              value={visibility}
              onChange={setVisibility}
              data-testid="speologie-visibility"
              options={VISIBILITIES.map((v) => ({ value: v, label: t(`caves.visibilityValues.${v}`) }))}
            />
          </Space>
          <Space orientation="vertical" size={2}>
            <Typography.Text type="secondary">{t('nav.cavingGroups')}</Typography.Text>
            <Select
              style={{ width: 240 }}
              allowClear
              value={cavingGroupId}
              onChange={(id) => setCavingGroupId(id ?? null)}
              placeholder={t('speologie.wizard.parentPlaceholder')}
              options={clubOptions(groups.data, t)}
            />
          </Space>
          <Checkbox
            checked={locationProtected}
            onChange={(e) => setLocationProtected(e.target.checked)}
            data-testid="speologie-location-protected"
          >
            {t('caves.fields.locationProtected')}
          </Checkbox>
        </Flex>
      </Card>

      <Flex gap={16} wrap align="start">
        <div style={{ flex: isMobile ? '1 1 100%' : '1 1 640px', minWidth: isMobile ? 0 : 400 }}>
          <Table<SpeologieCave>
            rowKey="id"
            size="small"
            scroll={{ x: 'max-content' }}
            loading={loading}
            dataSource={loaded}
            columns={columns}
            pagination={false}
            data-testid="speologie-candidates"
          />
        </div>
        <Card
          size="small"
          style={{ flex: isMobile ? '1 1 100%' : '1 1 380px', minWidth: isMobile ? 0 : 320 }}
          title={t('speologie.wizard.position')}
        >
          <CataloguePlacementMap
            placed={placed}
            placingId={placingId}
            onPlace={(id, [lon, lat]) => {
              const cave = loaded.find((c) => c.id === id);
              if (cave) setDecision(cave, { longitude: lon, latitude: lat });
              setPlacingId(null);
            }}
          />
        </Card>
      </Flex>

      <Modal
        open={result !== null}
        destroyOnHidden
        title={t('speologie.result.title')}
        onCancel={() => setResult(null)}
        footer={[
          <Button key="caves" type="primary" onClick={() => void navigate('/caves?unplaced=true')}>
            {t('speologie.result.viewCaves')}
          </Button>,
        ]}
      >
        {result ? (
          <Space orientation="vertical" size="middle" style={{ width: '100%' }}>
            <Flex gap={24}>
              <Statistic title={t('speologie.result.created')} value={result.createdCount} />
              <Statistic title={t('speologie.result.updated')} value={result.updatedCount} />
              <Statistic title={t('speologie.result.skipped')} value={result.skippedCount} />
            </Flex>
            {result.failures.length > 0 ? (
              <div>
                <Typography.Text strong>{t('speologie.result.failures')}</Typography.Text>
                <ul>
                  {result.failures.map((f) => (
                    <li key={f.speologieId}>
                      {f.title ?? f.speologieId}: {speologieFailureReason(f, t)}
                    </li>
                  ))}
                </ul>
              </div>
            ) : null}
            <Typography.Text type="secondary">{t('speologie.result.undoHint')}</Typography.Text>
          </Space>
        ) : null}
      </Modal>
    </Flex>
  );
}
