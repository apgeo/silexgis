// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo } from 'react';
import { Modal, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { surveyModelReadableByViewer, useSurveyModels } from '../../api/hooks.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';
import { karstDrawingPalette } from '../../map/markerPalette.ts';
import CaveViewPanel from '../caveview/CaveViewPanel.tsx';

/** Two stations of a survey that are worth a second look, and which list they are from. */
export interface KarstPlace {
  list: 'wallShots' | 'joints' | 'loops';
  from: string;
  to: string;
  distanceM: number | null;
}

/**
 * The metres taken in about the first station: enough for the second to be in view whichever way it
 * lies, and for some passage around them. A wall shot's length is not stated, and few are longer.
 */
const spanOf = (distanceM: number | null) => (distanceM === null ? 40 : Math.max(20, distanceM * 4));

/**
 * A place worth checking on the survey's own model: the camera goes to the first station, and both
 * are marked by name.
 *
 * The window is destroyed when it closes, because a viewer holds one of the browser's few drawing
 * contexts.
 */
export default function KarstPlaceModal({
  caveId,
  surveyModelId,
  place,
  onClose,
}: {
  caveId: string;
  surveyModelId: string;
  place: KarstPlace;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const { data: models, isPending } = useSurveyModels(caveId);
  const model = models?.find((entry) => entry.id === surveyModelId);
  const { list, from, to, distanceM } = place;

  const focusRequest = useMemo(() => ({ kind: 'station' as const, ref: from, span: spanOf(distanceM) }), [from, distanceM]);
  const stationMarks = useMemo(
    () => [from, to].map((station) => ({ station, label: station, color: karstDrawingPalette.place })),
    [from, to],
  );

  return (
    <Modal
      open
      title={`${t(`statistics.analyses.cleanUp.${list}`)} — ${from}, ${to}`}
      onCancel={onClose}
      footer={null}
      width="min(1200px, 95vw)"
      destroyOnHidden
      data-testid="karst-place"
    >
      <Typography.Paragraph type="secondary" style={{ marginBottom: 8 }}>
        {t('statistics.analyses.cleanUp.marked')}
        {distanceM !== null && ` ${t('statistics.analyses.cleanUp.apart', { value: formatFigure(distanceM, i18n.language, 2) })}`}
      </Typography.Paragraph>
      {model && surveyModelReadableByViewer(model) ? (
        <CaveViewPanel
          fileUrl={model.modelUrl}
          fileName={viewerFileName(model)}
          height="65vh"
          toolbar
          focusRequest={focusRequest}
          stationMarks={stationMarks}
        />
      ) : isPending ? (
        <Spin />
      ) : (
        <Typography.Text type="secondary">{t('statistics.analyses.noModel')}</Typography.Text>
      )}
    </Modal>
  );
}
