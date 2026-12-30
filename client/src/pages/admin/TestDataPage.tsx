// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useState } from 'react';
import {
  Alert,
  App,
  Card,
  Collapse,
  Empty,
  Flex,
  Form,
  Input,
  InputNumber,
  Progress,
  Select,
  Space,
  Spin,
  Table,
  Tag,
  Typography,
} from 'antd';
import { DeleteOutlined, ExperimentOutlined, PlayCircleOutlined, StopOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import Button from '../../components/Button.tsx';
import PageHeader from '../../components/PageHeader.tsx';
import { ApiError } from '../../api/client.ts';
import {
  testDataRunIsBusy,
  useCancelTestDataRun,
  useRemoveTestDataRun,
  useStartTestDataRun,
  useTestDataCoverage,
  useTestDataOverview,
  type TestDataOverview,
  type TestDataProfile,
  type TestDataRun,
  type TestDataTable,
} from '../../api/hooks.ts';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';

type RunStatus = TestDataRun['status'];
type TableRole = TestDataTable['role'];
type ExistingData = TestDataOverview['existing'];

/** What the installation already holds, in the order it is told, and what each kind is called. */
const EXISTING_KEYS: Record<keyof ExistingData, string> = {
  caves: 'testData.existingKind.caves',
  places: 'testData.existingKind.places',
  trips: 'testData.existingKind.trips',
  gatherings: 'testData.existingKind.gatherings',
  people: 'testData.existingKind.people',
  documents: 'testData.existingKind.documents',
  maps: 'testData.existingKind.maps',
  surveys: 'testData.existingKind.surveys',
  other: 'testData.existingKind.other',
};
const EXISTING_KINDS = Object.keys(EXISTING_KEYS) as (keyof ExistingData)[];

/** The kinds there is something of, with how much: "caves: 3; trips: 1". */
function describeExisting(existing: Partial<ExistingData>, t: TFunction, number: (value: number) => string): string {
  return EXISTING_KINDS.filter((kind) => (existing[kind] ?? 0) > 0)
    .map((kind) => t(EXISTING_KEYS[kind], { n: number(existing[kind] ?? 0) }))
    .join('; ');
}

const STATUS_KEYS: Record<RunStatus, string> = {
  queued: 'testData.status.queued',
  running: 'testData.status.running',
  succeeded: 'testData.status.succeeded',
  failed: 'testData.status.failed',
  cancelled: 'testData.status.cancelled',
  removing: 'testData.status.removing',
  removed: 'testData.status.removed',
};

const STATUS_COLORS: Record<RunStatus, string> = {
  queued: 'default',
  running: 'processing',
  succeeded: 'success',
  failed: 'error',
  cancelled: 'warning',
  removing: 'processing',
  removed: 'default',
};

const ROLE_KEYS: Record<TableRole, string> = {
  generated: 'testData.role.generated',
  derived: 'testData.role.derived',
  planned: 'testData.role.planned',
  exempt: 'testData.role.exempt',
};

/** Counts the server reports by kind; a kind this client has no wording for is shown by its own name. */
const COUNT_KEYS: Record<string, string> = {
  massifs: 'testData.counts.massifs',
  karstAreas: 'testData.counts.karstAreas',
  caves: 'testData.counts.caves',
  entrances: 'testData.counts.entrances',
  protectedCaves: 'testData.counts.protectedCaves',
  tags: 'testData.counts.tags',
  users: 'testData.counts.users',
  cavers: 'testData.counts.cavers',
  cavingGroups: 'testData.counts.cavingGroups',
  cavingGroupMemberships: 'testData.counts.cavingGroupMemberships',
  permissionGroups: 'testData.counts.permissionGroups',
  permissionGroupMembers: 'testData.counts.permissionGroupMembers',
  accessEntries: 'testData.counts.accessEntries',
  userAddresses: 'testData.counts.userAddresses',
  userNotificationPreferences: 'testData.counts.userNotificationPreferences',
  calendarFeedTokens: 'testData.counts.calendarFeedTokens',
  apiAccessKeys: 'testData.counts.apiAccessKeys',
  featureLinks: 'testData.counts.featureLinks',
  featureExternalIds: 'testData.counts.featureExternalIds',
  featureShares: 'testData.counts.featureShares',
  caveQrPublications: 'testData.counts.caveQrPublications',
  linkKinds: 'testData.counts.linkKinds',
  caveTypes: 'testData.counts.caveTypes',
  entranceTypes: 'testData.counts.entranceTypes',
  rockTypes: 'testData.counts.rockTypes',
  featureTypes: 'testData.counts.featureTypes',
  springs: 'testData.counts.springs',
  caveSurveys: 'testData.counts.caveSurveys',
  surveyModels: 'testData.counts.surveyModels',
  surveySources: 'testData.counts.surveySources',
  caveDepthPlaces: 'testData.counts.caveDepthPlaces',
  caveLevelBands: 'testData.counts.caveLevelBands',
  documents: 'testData.counts.documents',
  documentVersions: 'testData.counts.documentVersions',
  files: 'testData.counts.files',
  tripLogs: 'testData.counts.tripLogs',
  resLinks: 'testData.counts.resLinks',
  expeditions: 'testData.counts.expeditions',
  events: 'testData.counts.events',
  checklists: 'testData.counts.checklists',
  tripTypes: 'testData.counts.tripTypes',
  tripParticipantRoles: 'testData.counts.tripParticipantRoles',
  expeditionRosterRoles: 'testData.counts.expeditionRosterRoles',
  resLinkRelationTypes: 'testData.counts.resLinkRelationTypes',
  mapViews: 'testData.counts.mapViews',
  savedFilters: 'testData.counts.savedFilters',
  reportTemplates: 'testData.counts.reportTemplates',
  cavePotentialModels: 'testData.counts.cavePotentialModels',
  cavingGroupAnnouncements: 'testData.counts.cavingGroupAnnouncements',
  albums: 'testData.counts.albums',
  featureSets: 'testData.counts.featureSets',
  cabinets: 'testData.counts.cabinets',
  documentTypes: 'testData.counts.documentTypes',
  uploadBatches: 'testData.counts.uploadBatches',
  backdated: 'testData.counts.backdated',
  geofiles: 'testData.counts.geofiles',
  georeferencedMaps: 'testData.counts.georeferencedMaps',
  rasterMaps: 'testData.counts.rasterMaps',
  importBatches: 'testData.counts.importBatches',
  geofileImportSessions: 'testData.counts.geofileImportSessions',
  photoImportSessions: 'testData.counts.photoImportSessions',
  tripImportSessions: 'testData.counts.tripImportSessions',
  speleolocImportSessions: 'testData.counts.speleolocImportSessions',
  mapLayers: 'testData.counts.mapLayers',
  surveyUploads: 'testData.counts.surveyUploads',
  surveyUploadPublicLinks: 'testData.counts.surveyUploadPublicLinks',
  userSurveyUploadPreferences: 'testData.counts.userSurveyUploadPreferences',
  syncSets: 'testData.counts.syncSets',
  tripRecordings: 'testData.counts.tripRecordings',
  devicePersons: 'testData.counts.devicePersons',
  processingProfiles: 'testData.counts.processingProfiles',
  termRuleSets: 'testData.counts.termRuleSets',
  terrainBuilds: 'testData.counts.terrainBuilds',
  terrainDerivativeLayers: 'testData.counts.terrainDerivativeLayers',
  accountDataExports: 'testData.counts.accountDataExports',
  busyTagItems: 'testData.counts.busyTagItems',
  busyCaveLinks: 'testData.counts.busyCaveLinks',
};

/** What a running run is doing now, by the phase code the server writes; a phase this client has no wording for is shown by its code. */
const PHASE_KEYS: Record<string, string> = {
  plan: 'testData.phases.plan',
  vocabulary: 'testData.phases.vocabulary',
  accounts: 'testData.phases.accounts',
  clubs: 'testData.phases.clubs',
  cavers: 'testData.phases.cavers',
  regions: 'testData.phases.regions',
  caves: 'testData.phases.caves',
  underground: 'testData.phases.underground',
  grants: 'testData.phases.grants',
  expeditions: 'testData.phases.expeditions',
  trips: 'testData.phases.trips',
  events: 'testData.phases.events',
  links: 'testData.phases.links',
  documents: 'testData.phases.documents',
  geodata: 'testData.phases.geodata',
  backdate: 'testData.phases.backdate',
};

/** The parts of the generator a planned table waits for; a part this client has no wording for is shown by its code. */
const PART_KEYS: Record<string, string> = {
  geography: 'testData.part.geography',
  people: 'testData.part.people',
  underground: 'testData.part.underground',
  activity: 'testData.part.activity',
  documents: 'testData.part.documents',
  geodata: 'testData.part.geodata',
  accounts: 'testData.part.accounts',
};

const PROFILE_NAMES = ['small', 'default', 'large'] as const;
type ProfileName = (typeof PROFILE_NAMES)[number];

const PROFILE_KEYS: Record<ProfileName, string> = {
  small: 'testData.profiles.small',
  default: 'testData.profiles.default',
  large: 'testData.profiles.large',
};

/**
 * The administrators' test-data generator.
 *
 * A run is started from a shipped profile, edited here if wanted — the few knobs most people
 * change as fields, the whole document as JSON. The server refuses a run beside data it did not
 * generate until that is confirmed, which this page asks in a dialog naming how much is there.
 * Runs are listed newest first with their progress, what they wrote (counts only) and a way to
 * remove each; the page asks the server again every two seconds only while one is going.
 */
export default function TestDataPage() {
  const { t, i18n } = useTranslation();
  const { message, modal } = App.useApp();
  const overview = useTestDataOverview();
  const start = useStartTestDataRun();
  const cancel = useCancelTestDataRun();
  const remove = useRemoveTestDataRun();
  const [profileName, setProfileName] = useState<ProfileName>('small');
  const [profileText, setProfileText] = useState('');
  const [expanded, setExpanded] = useState<string[]>([]);
  const [accountPassword, setAccountPassword] = useState('');

  const profiles = overview.data?.profiles;
  useEffect(() => {
    if (profiles && profileText === '') {
      setProfileText(JSON.stringify(profiles[profileName], null, 2));
    }
  }, [profiles, profileName, profileText]);

  const parsed = useMemo((): TestDataProfile | null => {
    try {
      return JSON.parse(profileText) as TestDataProfile;
    } catch {
      return null;
    }
  }, [profileText]);

  const choose = (name: ProfileName) => {
    setProfileName(name);
    if (profiles) {
      setProfileText(JSON.stringify(profiles[name], null, 2));
    }
  };

  const patch = (change: (p: TestDataProfile) => TestDataProfile) => {
    if (parsed) {
      setProfileText(JSON.stringify(change(parsed), null, 2));
    }
  };

  const when = (value: string | null | undefined) => (value ? new Date(value).toLocaleString(i18n.language) : '—');
  const number = (value: number) => value.toLocaleString(i18n.language);

  const run = async (confirmAlongsideExistingData: boolean) => {
    if (!parsed) {
      message.error(t('testData.jsonInvalid'));
      return;
    }
    try {
      await start.mutateAsync({ profile: parsed, confirmAlongsideExistingData, accountPassword: accountPassword || null });
      message.success(t('testData.started'));
    } catch (error) {
      if (error instanceof ApiError && error.code === 'testdata.existing_data_confirm_required') {
        const existing = error.problem?.existing as Partial<ExistingData> | undefined;
        modal.confirm({
          title: t('testData.existingTitle'),
          content: t('testData.existingBody', {
            what: describeExisting(existing ?? {}, t, number),
          }),
          okText: t('testData.existingOk'),
          cancelText: t('common.cancel'),
          onOk: () => run(true),
        });
        return;
      }
      if (error instanceof ApiError && error.code === 'testdata.run_in_progress') {
        message.warning(t('testData.runInProgress'));
        return;
      }
      if (error instanceof ApiError && error.code === 'testdata.profile_invalid') {
        message.error(t('testData.profileInvalid', { problems: error.detail ?? '' }));
        return;
      }
      if (error instanceof ApiError && error.code === 'testdata.password_invalid') {
        message.error(t('testData.passwordInvalid', { problems: error.detail ?? '' }));
        return;
      }
      message.error(t('testData.startFailed'));
    }
  };

  /**
   * Why removing or cancelling a run was refused. The server says when the run has moved on since
   * the list was read — finished before the cancel arrived, already removed or still going — and
   * each of those is told as such rather than as a failure to try again.
   */
  const runRefusal = (error: unknown, fallbackKey: string) => {
    const code = error instanceof ApiError ? error.code : undefined;
    switch (code) {
      case 'testdata.run_not_found':
        return t('testData.runGone');
      case 'testdata.run_not_removable':
        return t('testData.notRemovable');
      case 'testdata.run_not_cancellable':
        return t('testData.notCancellable');
      default:
        return t(fallbackKey);
    }
  };

  const confirmRemove = (row: TestDataRun) => {
    modal.confirm({
      title: t('testData.removeTitle'),
      content: t('testData.removeBody'),
      okText: t('testData.remove'),
      okButtonProps: { danger: true },
      cancelText: t('common.cancel'),
      onOk: async () => {
        try {
          await remove.mutateAsync(row.id);
        } catch (error) {
          message.error(runRefusal(error, 'testData.removeFailed'));
        }
      },
    });
  };

  const stop = async (row: TestDataRun) => {
    try {
      await cancel.mutateAsync(row.id);
    } catch (error) {
      message.error(runRefusal(error, 'testData.cancelFailed'));
    }
  };

  const header = (
    <>
      <PageHeader
        title={
          <>
            <ExperimentOutlined /> {t('testData.title')}
          </>
        }
        style={{ marginBottom: 4 }}
      />
      <Typography.Paragraph type="secondary">{t('testData.intro')}</Typography.Paragraph>
    </>
  );

  if (overview.isLoading) {
    return (
      <div style={{ padding: 24, maxWidth: 1200 }}>
        {header}
        <Spin />
      </div>
    );
  }
  if (overview.isError || !overview.data) {
    const disabled = overview.error instanceof ApiError && overview.error.code === 'testdata.disabled';
    return (
      <div style={{ padding: 24, maxWidth: 1200 }}>
        {header}
        <Alert type={disabled ? 'info' : 'error'} showIcon title={t(disabled ? 'testData.disabled' : 'testData.loadFailed')} />
      </div>
    );
  }

  const data = overview.data;
  const busy = data.runs.some(testDataRunIsBusy);
  const existing = data.existing;
  const hasExisting = EXISTING_KINDS.some((kind) => existing[kind] > 0);

  return (
    <div style={{ padding: 24, maxWidth: 1200 }} data-testid="test-data-page">
      {header}

      <Card size="small" title={t('testData.newRun')} style={{ marginBottom: 16 }}>
        {hasExisting && (
          <Alert
            type="warning"
            showIcon
            style={{ marginBottom: 12 }}
            title={t('testData.existingNote', {
              what: describeExisting(existing, t, number),
            })}
          />
        )}
        <Form layout="vertical">
          <Space wrap size="large" align="start">
            <Form.Item label={t('testData.profile')} style={{ minWidth: 220 }}>
              <Select<ProfileName>
                aria-label={t('testData.profile')}
                value={profileName}
                onChange={choose}
                options={PROFILE_NAMES.map((name) => ({ value: name, label: t(PROFILE_KEYS[name]) }))}
                data-testid="test-data-profile"
              />
            </Form.Item>
            <Form.Item label={t('testData.language')}>
              <Select<string>
                aria-label={t('testData.language')}
                value={parsed?.locale ?? 'ro'}
                disabled={!parsed}
                onChange={(value) => patch((p) => ({ ...p, locale: value }))}
                options={LANGUAGES.map((code) => ({ value: code, label: t(LANGUAGE_KEYS[code]) }))}
                style={{ minWidth: 140 }}
                data-testid="test-data-language"
              />
            </Form.Item>
            <Form.Item label={t('testData.caveCount')}>
              <InputNumber
                aria-label={t('testData.caveCount')}
                min={1}
                max={data.maxCaves}
                value={parsed?.caves?.count}
                disabled={!parsed}
                onChange={(value) => value !== null && patch((p) => ({ ...p, caves: { ...p.caves, count: value } }))}
                data-testid="test-data-caves"
              />
            </Form.Item>
            <Form.Item label={t('testData.seed')}>
              <InputNumber
                aria-label={t('testData.seed')}
                value={parsed?.seed}
                disabled={!parsed}
                onChange={(value) => value !== null && patch((p) => ({ ...p, seed: value }))}
                data-testid="test-data-seed"
              />
            </Form.Item>
            <Form.Item label={t('testData.caverCount')}>
              <InputNumber
                aria-label={t('testData.caverCount')}
                min={0}
                value={parsed?.people?.cavers}
                disabled={!parsed}
                onChange={(value) => value !== null && patch((p) => ({ ...p, people: { ...p.people, cavers: value } }))}
                data-testid="test-data-cavers"
              />
            </Form.Item>
            <Form.Item label={t('testData.accountCount')}>
              <InputNumber
                aria-label={t('testData.accountCount')}
                min={0}
                max={parsed?.people?.cavers}
                value={parsed?.people?.accounts}
                disabled={!parsed}
                onChange={(value) => value !== null && patch((p) => ({ ...p, people: { ...p.people, accounts: value } }))}
                data-testid="test-data-accounts"
              />
            </Form.Item>
          </Space>
          <Form.Item label={t('testData.accountPassword')} extra={t('testData.accountPasswordHelp')} style={{ maxWidth: 520 }}>
            <Input.Password
              aria-label={t('testData.accountPassword')}
              value={accountPassword}
              onChange={(event) => setAccountPassword(event.target.value)}
              autoComplete="new-password"
              data-testid="test-data-password"
            />
          </Form.Item>
          <Form.Item
            label={t('testData.json')}
            extra={t('testData.jsonHelp')}
            validateStatus={parsed ? undefined : 'error'}
            help={parsed ? undefined : t('testData.jsonInvalid')}
          >
            <Input.TextArea
              aria-label={t('testData.json')}
              value={profileText}
              onChange={(event) => setProfileText(event.target.value)}
              autoSize={{ minRows: 6, maxRows: 12 }}
              spellCheck={false}
              style={{ fontFamily: 'monospace' }}
              data-testid="test-data-json"
            />
          </Form.Item>
          <Button
            type="primary"
            icon={<PlayCircleOutlined />}
            disabled={!parsed || busy}
            loading={start.isPending}
            onClick={() => void run(false)}
            data-testid="test-data-start"
          >
            {t('testData.start')}
          </Button>
        </Form>
      </Card>

      <Card size="small" title={t('testData.runs')} style={{ marginBottom: 16 }}>
        {data.runs.length === 0 ? (
          <Empty description={t('testData.noRuns')} />
        ) : (
          <Table<TestDataRun>
            rowKey="id"
            size="small"
            pagination={false}
            dataSource={data.runs}
            expandable={{
              columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
              expandedRowKeys: expanded,
              onExpandedRowsChange: (keys) => setExpanded(keys as string[]),
              expandedRowRender: (row) => <RunDetails run={row} />,
            }}
            columns={[
              { title: t('testData.created'), dataIndex: 'createdAt', render: (value: string) => when(value) },
              {
                title: t('testData.statusLabel'),
                render: (_, row) => (
                  <Space size={4} wrap>
                    <Tag color={STATUS_COLORS[row.status]}>{t(STATUS_KEYS[row.status])}</Tag>
                    {row.alongsideExistingData && <Tag>{t('testData.alongside')}</Tag>}
                  </Space>
                ),
              },
              {
                title: t('testData.progress'),
                render: (_, row) =>
                  row.progressTotal > 0 ? (
                    <Flex vertical gap={0}>
                      <Progress
                        size="small"
                        style={{ minWidth: 140 }}
                        percent={Math.round((100 * row.progressDone) / row.progressTotal)}
                        status={row.status === 'failed' ? 'exception' : row.status === 'running' ? 'active' : undefined}
                      />
                      {row.phase && (
                        <Typography.Text type="secondary" data-testid="test-data-phase">
                          {PHASE_KEYS[row.phase] ? t(PHASE_KEYS[row.phase]) : row.phase}
                        </Typography.Text>
                      )}
                    </Flex>
                  ) : null,
              },
              {
                title: t('testData.countsLabel'),
                render: (_, row) => (
                  <Typography.Text>
                    {Object.entries(row.counts)
                      .map(([kind, count]) => `${COUNT_KEYS[kind] ? t(COUNT_KEYS[kind]) : kind}: ${number(count)}`)
                      .join(' · ')}
                  </Typography.Text>
                ),
              },
              { title: t('testData.seed'), dataIndex: 'seed' },
              {
                title: <HiddenTitle>{t('a11y.actionsColumn')}</HiddenTitle>,
                render: (_, row) => (
                  <Space>
                    {(row.status === 'queued' || row.status === 'running') && (
                      <Button size="small" icon={<StopOutlined />} onClick={() => void stop(row)} data-testid="test-data-cancel">
                        {t('testData.cancel')}
                      </Button>
                    )}
                    {(row.status === 'succeeded' || row.status === 'failed' || row.status === 'cancelled') && (
                      <Button
                        size="small"
                        danger
                        icon={<DeleteOutlined />}
                        disabled={busy}
                        onClick={() => confirmRemove(row)}
                        data-testid="test-data-remove"
                      >
                        {t('testData.remove')}
                      </Button>
                    )}
                  </Space>
                ),
              },
            ]}
          />
        )}
      </Card>

      <Collapse
        items={[
          {
            key: 'tables',
            label: t('testData.tables'),
            children: (
              <Table<TestDataTable>
                rowKey="table"
                size="small"
                pagination={{ pageSize: 50 }}
                dataSource={data.tables}
                columns={[
                  { title: t('testData.table'), dataIndex: 'table' },
                  {
                    title: t('testData.roleLabel'),
                    render: (_, row) => (
                      <Space size={4}>
                        <Tag>{t(ROLE_KEYS[row.role])}</Tag>
                        {row.role === 'planned' && row.part && <span>{PART_KEYS[row.part] ? t(PART_KEYS[row.part]) : row.part}</span>}
                      </Space>
                    ),
                  },
                  { title: t('testData.note'), dataIndex: 'note' },
                ]}
              />
            ),
          },
        ]}
      />
    </div>
  );
}

/** The language packs a run can write in. */
const LANGUAGES = ['ro', 'en'] as const;

const LANGUAGE_KEYS: Record<(typeof LANGUAGES)[number], string> = {
  ro: 'testData.languages.ro',
  en: 'testData.languages.en',
};

/** The keys of the notes the server writes as codes (`code` or `code:count`). */
const NOTE_KEYS: Record<string, string> = {
  keptInUse: 'testData.noteCodes.keptInUse',
  keptBeneath: 'testData.noteCodes.keptBeneath',
  inventedElevations: 'testData.noteCodes.inventedElevations',
  terrainElevations: 'testData.noteCodes.terrainElevations',
  clubOnlyAsSignedIn: 'testData.noteCodes.clubOnlyAsSignedIn',
  codesTaken: 'testData.noteCodes.codesTaken',
  emailsTaken: 'testData.noteCodes.emailsTaken',
  accountsSharePassword: 'testData.noteCodes.accountsSharePassword',
  accountsWithoutPassword: 'testData.noteCodes.accountsWithoutPassword',
  peopleKeptInUse: 'testData.noteCodes.peopleKeptInUse',
  noPublicationsBesideData: 'testData.noteCodes.noPublicationsBesideData',
  restrictedCavesUnfiled: 'testData.noteCodes.restrictedCavesUnfiled',
  noTerrainBuild: 'testData.noteCodes.noTerrainBuild',
  noTerrainDerivatives: 'testData.noteCodes.noTerrainDerivatives',
  terrainKept: 'testData.noteCodes.terrainKept',
};

/** A run's note in the reader's language; one this page does not know is shown as stored. */
function noteText(note: string, t: TFunction): string {
  const [code, count] = note.split(':');
  const key = NOTE_KEYS[code];
  if (!key) return note;
  return t(key, { count: count === undefined ? undefined : Number(count) });
}

/** One run's notes, error and coverage, read when the row is opened. */
function RunDetails({ run }: { run: TestDataRun }) {
  const { t, i18n } = useTranslation();
  const coverage = useTestDataCoverage(run.status === 'removed' ? undefined : run.id);
  const number = (value: number) => value.toLocaleString(i18n.language);

  return (
    <Flex vertical gap={8} data-testid="test-data-run-details">
      {run.error && <Alert type="error" showIcon title={run.error} />}
      {run.notes.length > 0 && (
        <div>
          <Typography.Text strong>{t('testData.notes')}</Typography.Text>
          <ul style={{ margin: 0 }}>
            {run.notes.map((note) => (
              <li key={note}>{noteText(note, t)}</li>
            ))}
          </ul>
        </div>
      )}
      {run.status !== 'removed' && (
        <div>
          <Typography.Text strong>{t('testData.coverage')}</Typography.Text>
          {coverage.isLoading ? (
            <Spin size="small" />
          ) : (
            <Table
              rowKey="table"
              size="small"
              pagination={false}
              dataSource={coverage.data ?? []}
              columns={[
                { title: t('testData.table'), dataIndex: 'table' },
                { title: t('testData.rows'), dataIndex: 'rows', render: (value: number) => number(value) },
                {
                  title: t('testData.emptyColumns'),
                  render: (_, row) => {
                    const empty = row.columns.filter((c) => c.nonNull === 0).map((c) => c.column);
                    return empty.length === 0 ? t('testData.noEmptyColumns') : empty.join(', ');
                  },
                },
              ]}
            />
          )}
        </div>
      )}
    </Flex>
  );
}
