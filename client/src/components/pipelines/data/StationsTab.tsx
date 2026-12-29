// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Form, Input, Modal, Segmented, Space, Table, Typography } from 'antd';
import Button from '../../Button.tsx';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useActOnPipelineDataStation,
  usePipelineData,
  usePipelineDataStations,
  useTakePipelineDataStationsFrom,
  type EvidenceFilter,
  type StationAct,
  type StationKind,
  type SurveyStation,
  type TargetData,
} from '../../../api/hooks/pipelineData.ts';
import { pipelineDataCodeText, pipelineDataRequestErrorText } from '../pipelineDataProblems.ts';
import EntranceMoveDialog from './EntranceMoveDialog.tsx';
import { EVIDENCE_FILTERS } from './pipelineDataValues.ts';

/**
 * The entrance or the continuation stations of a repository's survey — and, beside the latter, the
 * continuations drawn on its maps — for a person to bind each to an entrance or a lead of the cave,
 * or to add it as a new one at the survey's place. A drawn one has its nearest station's place, and
 * is said to be approximate. Binding moves nothing: an entrance keeps the place the register gives
 * it until somebody moves it to the survey's, which is asked in a dialog of its own, the one place
 * here that shows a position.
 */
export default function StationsTab({ projectId, kind, canBind }: { projectId: string; kind: StationKind; canBind: boolean }) {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const [filter, setFilter] = useState<EvidenceFilter | 'all'>('open');
  const [page, setPage] = useState(1);
  const [creating, setCreating] = useState<SurveyStation | null>(null);
  const [moving, setMoving] = useState<SurveyStation | null>(null);
  const { data: state } = usePipelineData(projectId);
  const { data, isLoading } = usePipelineDataStations(projectId, kind, filter === 'all' ? undefined : filter, page);
  const act = useActOnPipelineDataStation(projectId);
  const targets = (state?.targets ?? []).filter((target) => target.allowed);

  /** Sends one act; a refusal is said in place and answered as false. */
  const run = (station: SurveyStation, body: StationAct) =>
    act.mutateAsync({ bindingId: station.id, act: body }).then(
      () => true,
      (error: unknown) => {
        void message.error(pipelineDataRequestErrorText(error, t));
        return false;
      },
    );

  /** Creates at the station's place; a far one asks a second, explicit time. */
  const create = async (station: SurveyStation, name: string) => {
    if (station.verdict === 'far') {
      const sure = await modal.confirm({
        title: t('pipelineData.stations.farTitle'),
        content: t('pipelineData.stations.farConfirm', { distance: distanceText(station.caveDistanceM, t) }),
        okText: t('pipelineData.stations.farOk'),
      });
      if (!sure) {
        return false;
      }
    }

    return run(station, { action: 'create', name, confirmFar: station.verdict === 'far' });
  };

  return (
    <div data-testid={`pipeline-data-${kind}s`}>
      {targets.map((target) => (
        <TargetLine key={target.targetId} projectId={projectId} kind={kind} target={target} canBind={canBind} />
      ))}
      <Segmented
        value={filter}
        onChange={(value) => {
          setFilter(value as EvidenceFilter | 'all');
          setPage(1);
        }}
        options={EVIDENCE_FILTERS.map((value) => ({ value, label: t(`pipelineData.filter.${value}`) }))}
      />
      <Table<SurveyStation>
        size="small"
        rowKey="id"
        loading={isLoading}
        dataSource={data?.items ?? []}
        pagination={{ current: page, pageSize: data?.pageSize ?? 50, total: data?.totalItems ?? 0, onChange: setPage }}
        columns={[
          {
            key: 'station',
            title: kind === 'entrance' ? t('pipelineData.stations.station') : t('pipelineData.stations.lead'),
            render: (_, row) => (
              <Space orientation="vertical" size={0}>
                {row.source === 'drawing' ? (
                  <>
                    <span>{row.text}</span>
                    <Typography.Text type="secondary">
                      {row.stationName
                        ? t('pipelineData.stations.drawnNear', { station: row.stationName })
                        : t('pipelineData.stations.drawnNowhere')}
                    </Typography.Text>
                  </>
                ) : (
                  <>
                    <span>{row.stationName}</span>
                    {row.text && <span>{row.text}</span>}
                  </>
                )}
                {row.exploredM != null && (
                  <Typography.Text type="secondary">{t('pipelineData.stations.explored', { metres: Number(row.exploredM) })}</Typography.Text>
                )}
                {row.surveyPath && <Typography.Text type="secondary">{row.surveyPath}</Typography.Text>}
                {!row.present && (
                  <Typography.Text type="secondary">
                    {row.source === 'drawing' ? t('pipelineData.stations.notDrawn') : t('pipelineData.stations.notMarked')}
                  </Typography.Text>
                )}
              </Space>
            ),
          },
          {
            key: 'near',
            title: t('pipelineData.stations.near'),
            render: (_, row) => <Typography.Text type={row.verdict === 'far' ? 'warning' : undefined}>{nearText(row, t)}</Typography.Text>,
          },
          {
            key: 'bound',
            title: t('pipelineData.stations.bound'),
            render: (_, row) =>
              row.state !== 'bound' ? null : row.boundGone ? (
                <Typography.Text type="secondary">{t('pipelineData.stations.boundGone')}</Typography.Text>
              ) : row.bound ? (
                <Space orientation="vertical" size={0}>
                  <span>{row.bound.name ?? t('pipelineData.stations.unnamedFeature')}</span>
                  {row.distanceM != null && (
                    <Typography.Text type="secondary">
                      {t('pipelineData.stations.boundDistance', { distance: distanceText(row.distanceM, t) })}
                    </Typography.Text>
                  )}
                  {canBind && row.move != null && row.move !== 'available' && (
                    <Typography.Text type="secondary">{t(`pipelineData.move.why.${row.move}`)}</Typography.Text>
                  )}
                </Space>
              ) : (
                <Typography.Text type="secondary">{t('pipelineData.stations.boundHidden')}</Typography.Text>
              ),
          },
          {
            key: 'acts',
            title: '',
            render: (_, row) =>
              !canBind ? null : row.state === 'open' && row.present ? (
                <Space wrap>
                  {row.nearest && (row.verdict === 'matches' || row.verdict === 'near') && (
                    <Button size="small" onClick={() => void run(row, { action: 'bind', featureId: row.nearest!.id })}>
                      {t('pipelineData.stations.bind')}
                    </Button>
                  )}
                  {row.verdict != null && (
                    <Button size="small" onClick={() => setCreating(row)}>
                      {kind === 'entrance' ? t('pipelineData.stations.createEntrance') : t('pipelineData.stations.createLead')}
                    </Button>
                  )}
                  <Button size="small" onClick={() => void run(row, { action: 'ignore' })}>
                    {t('pipelineData.stations.ignore')}
                  </Button>
                </Space>
              ) : row.state === 'bound' ? (
                <Space wrap>
                  {row.move === 'available' && row.distanceM !== 0 && (
                    <Button size="small" onClick={() => setMoving(row)}>
                      {t('pipelineData.move.button')}
                    </Button>
                  )}
                  <Button size="small" onClick={() => void run(row, { action: 'unbind' })}>
                    {t('pipelineData.stations.unbind')}
                  </Button>
                </Space>
              ) : row.state !== 'open' ? (
                <Button size="small" onClick={() => void run(row, { action: 'reopen' })}>
                  {t('pipelineData.reopen')}
                </Button>
              ) : null,
          },
        ]}
      />
      <Typography.Paragraph type="secondary">{t('pipelineData.stations.nothingDeleted')}</Typography.Paragraph>
      {moving && <EntranceMoveDialog projectId={projectId} station={moving} onClose={() => setMoving(null)} />}
      {creating && (
        <CreateDialog
          kind={kind}
          station={creating}
          onClose={() => setCreating(null)}
          onCreate={(name) => create(creating, name).then((done) => done && setCreating(null))}
        />
      )}
    </div>
  );
}

/**
 * A target's line above the table: unnamed stations left out, no coordinate system, a model no longer
 * published; and above the leads, where the ones drawn on the maps stand.
 */
function TargetLine({
  projectId,
  kind,
  target,
  canBind,
}: {
  projectId: string;
  kind: StationKind;
  target: TargetData;
  canBind: boolean;
}) {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const take = useTakePipelineDataStationsFrom(projectId);

  /** Says first how many bound stations the other model lacks, then takes the evidence from it. */
  const switchTo = async (output: string) => {
    try {
      const preview = await take.mutateAsync({ target: target.targetId, output, preview: true });
      const sure = await modal.confirm({
        title: t('pipelineData.stations.sourceTitle', { output }),
        content: t('pipelineData.stations.sourceConfirm', { count: preview.boundMissing }),
        okText: t('pipelineData.stations.sourceOk'),
      });
      if (sure) {
        await take.mutateAsync({ target: target.targetId, output, preview: false });
      }
    } catch (error) {
      void message.error(pipelineDataRequestErrorText(error, t));
    }
  };

  return (
    <Space orientation="vertical" size={0} data-testid={`pipeline-data-stations-${target.targetId}`}>
      {target.unnamedStations > 0 && (
        <Typography.Text type="secondary">{t('pipelineData.stations.unnamed', { count: target.unnamedStations })}</Typography.Text>
      )}
      {!target.georeferenced && <Typography.Text type="secondary">{t('pipelineData.stations.notGeoreferenced')}</Typography.Text>}
      {kind === 'lead' && target.kinds.includes('leads') && <DrawnLeadsLine target={target} />}
      {target.stationsModelGone && (
        <Space wrap>
          <Typography.Text type="warning">{t('pipelineData.stations.modelGone')}</Typography.Text>
          {canBind &&
            target.stationsOtherOutputs.map((output) => (
              <Button key={output} size="small" loading={take.isPending} onClick={() => void switchTo(output)}>
                {t('pipelineData.stations.takeFrom', { output })}
              </Button>
            ))}
        </Space>
      )}
    </Space>
  );
}

/** Where the leads drawn on a target's maps stand: no list of them, not read yet, not readable, or lines left out. */
function DrawnLeadsLine({ target }: { target: TargetData }) {
  const { t } = useTranslation();
  switch (target.drawnLeads) {
    case 'none':
      return <Typography.Text type="secondary">{t('pipelineData.stations.drawnNone')}</Typography.Text>;
    case 'waiting':
      return <Typography.Text type="secondary">{t('pipelineData.stations.drawnWaiting')}</Typography.Text>;
    case 'failed':
      return (
        <Typography.Text type="warning">
          {t('pipelineData.stations.drawnFailed', { reason: pipelineDataCodeText(target.drawnLeadsError ?? '', null, t) })}
        </Typography.Text>
      );
    default:
      return target.drawnLeadsUnreadable > 0 ? (
        <Typography.Text type="secondary">
          {t('pipelineData.stations.drawnUnreadable', { count: target.drawnLeadsUnreadable })}
        </Typography.Text>
      ) : null;
  }
}

function CreateDialog({
  kind,
  station,
  onClose,
  onCreate,
}: {
  kind: StationKind;
  station: SurveyStation;
  onClose: () => void;
  onCreate: (name: string) => Promise<unknown>;
}) {
  const { t } = useTranslation();
  const drawn = station.source === 'drawing';
  const [name, setName] = useState(drawn ? (station.text ?? '').slice(0, 200) : station.stationName);
  const [busy, setBusy] = useState(false);
  const title = kind === 'entrance' ? t('pipelineData.stations.createEntranceTitle') : t('pipelineData.stations.createLeadTitle');
  return (
    <Modal
      open
      title={title}
      okText={t('pipelineData.stations.createOk')}
      okButtonProps={{ disabled: name.trim() === '', loading: busy }}
      onCancel={onClose}
      onOk={() => {
        setBusy(true);
        void onCreate(name.trim()).finally(() => setBusy(false));
      }}
    >
      <Form layout="vertical">
        <Form.Item label={t('pipelineData.stations.name')} htmlFor="pipeline-data-station-name">
          <Input id="pipeline-data-station-name" value={name} maxLength={200} onChange={(event) => setName(event.target.value)} />
        </Form.Item>
      </Form>
      <Typography.Paragraph>{t('pipelineData.stations.createHelp')}</Typography.Paragraph>
      {drawn && (
        <Typography.Paragraph type="warning">
          {t('pipelineData.stations.createDrawn', { station: station.stationName })}
        </Typography.Paragraph>
      )}
      {station.caveDistanceM != null && (
        <Typography.Paragraph type={station.verdict === 'far' ? 'warning' : undefined}>
          {t('pipelineData.stations.caveDistance', { distance: station.caveDistanceM })}
        </Typography.Paragraph>
      )}
      {kind === 'lead' && <Typography.Paragraph type="secondary">{t('pipelineData.stations.leadBoard')}</Typography.Paragraph>}
    </Modal>
  );
}

/** A distance for a sentence: metres up to a kilometre, kilometres past it. */
function distanceText(metres: number | null | undefined, t: ReturnType<typeof useTranslation>['t']): string {
  if (metres == null) {
    return '';
  }

  return metres < 1000 ? t('pipelineData.stations.metres', { value: metres }) : t('pipelineData.stations.kilometres', { value: (metres / 1000).toFixed(1) });
}

/** What was found near a station, in words. */
function nearText(row: SurveyStation, t: ReturnType<typeof useTranslation>['t']): string {
  switch (row.verdict) {
    case 'matches':
    case 'near':
      return row.nearest
        ? t('pipelineData.stations.matches', { distance: row.distanceM ?? 0, name: row.nearest.name ?? t('pipelineData.stations.unnamedFeature') })
        : t('pipelineData.stations.new');
    case 'far':
      return t('pipelineData.stations.far', { distance: distanceText(row.caveDistanceM, t) });
    case 'new':
      return t('pipelineData.stations.new');
    default:
      return '';
  }
}
