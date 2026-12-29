// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, App, Descriptions, Modal, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import {
  useMovePipelineDataEntrance,
  usePipelineDataEntranceMove,
  type EntranceMove,
  type SurveyStation,
} from '../../../api/hooks/pipelineData.ts';
import { formatCoordinate } from '../../../geo/coordinateFormat.ts';
import { useUiPrefsStore } from '../../../stores/uiPrefsStore.ts';
import { pipelineDataRequestErrorText } from '../pipelineDataProblems.ts';

/**
 * Moving an entrance to where the survey has it: both places, how far apart they are and the
 * survey's coordinate system, shown before anything is changed. Far apart is the ordinary sign of a
 * survey fixed in the wrong place, so that is asked about a second time. The server refuses the move
 * when either place changed after it was shown here, and the new ones are shown instead.
 */
export default function EntranceMoveDialog({
  projectId,
  station,
  onClose,
}: {
  projectId: string;
  station: SurveyStation;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const { data: move, error } = usePipelineDataEntranceMove(projectId, station.id);
  const act = useMovePipelineDataEntrance(projectId, station.id);

  const confirm = async (shown: EntranceMove) => {
    if (shown.far) {
      const sure = await modal.confirm({
        title: t('pipelineData.move.farTitle'),
        content: t('pipelineData.move.farConfirm', { distance: distanceText(shown.distanceM, t) }),
        okText: t('pipelineData.move.farOk'),
      });
      if (!sure) {
        return;
      }
    }

    try {
      await act.mutateAsync({ seen: shown.seen, confirmFar: shown.far });
      void message.success(t('pipelineData.move.done'));
      onClose();
    } catch (refused) {
      void message.error(pipelineDataRequestErrorText(refused, t));
    }
  };

  return (
    <Modal
      open
      title={t('pipelineData.move.title', { name: station.bound?.name ?? t('pipelineData.stations.unnamedFeature') })}
      okText={t('pipelineData.move.ok')}
      okButtonProps={{ disabled: !move, loading: act.isPending }}
      onOk={() => move && void confirm(move)}
      onCancel={onClose}
    >
      {error ? (
        <Alert type="error" showIcon title={pipelineDataRequestErrorText(error, t)} />
      ) : !move ? (
        <Spin />
      ) : (
        <div data-testid="pipeline-data-move">
          <Descriptions
            size="small"
            column={1}
            items={[
              { key: 'from', label: t('pipelineData.move.from'), children: <Place place={move.from} /> },
              { key: 'to', label: t('pipelineData.move.to', { station: station.stationName }), children: <Place place={move.to} /> },
              { key: 'distance', label: t('pipelineData.move.distance'), children: distanceText(move.distanceM, t) },
              {
                key: 'system',
                label: t('pipelineData.move.system'),
                children: move.epsg != null ? `EPSG:${move.epsg}` : t('pipelineData.move.systemUnknown'),
              },
            ]}
          />
          {move.far && <Alert type="warning" showIcon style={{ marginBottom: 12 }} title={t('pipelineData.move.far')} />}
          {move.isMain && <Typography.Paragraph>{t('pipelineData.move.main')}</Typography.Paragraph>}
          <Typography.Paragraph type="secondary">{t('pipelineData.move.help')}</Typography.Paragraph>
        </div>
      )}
    </Modal>
  );
}

/** A place in the format its reader chose, and its altitude. */
function Place({ place }: { place: EntranceMove['from'] }) {
  const { t } = useTranslation();
  const format = useUiPrefsStore((s) => s.coordinateFormat);
  const settings = useUiPrefsStore((s) => s.coordinateSettings);
  return (
    <span>
      {formatCoordinate(place.longitude, place.latitude, format, settings)}
      {' · '}
      {place.altitudeM != null
        ? t('pipelineData.move.altitude', { value: Number(place.altitudeM).toFixed(1) })
        : t('pipelineData.move.noAltitude')}
    </span>
  );
}

/** Metres to the decimetre while that says something, kilometres past a thousand of them. */
function distanceText(metres: number, t: ReturnType<typeof useTranslation>['t']): string {
  if (metres >= 1000) {
    return t('pipelineData.stations.kilometres', { value: (metres / 1000).toFixed(1) });
  }

  return t('pipelineData.stations.metres', { value: metres < 10 ? metres.toFixed(1) : Math.round(metres) });
}
