// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useState } from 'react';
import { Alert, Modal, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { surveyModelReadableByViewer, useSurveyModels } from '../../api/hooks.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import { karstLegColour } from '../../map/karstDrawingLayer.ts';
import { karstDrawingPalette } from '../../map/markerPalette.ts';
import type { KarstDrawing, KarstDrawingFigure } from '../../workspace/karstDrawing.ts';
import CaveViewPanel from '../caveview/CaveViewPanel.tsx';
import { KarstDrawingKey } from '../map/KarstDrawingLegend.tsx';

/**
 * An analysis of the passage network on the survey's own model, leg by leg.
 *
 * On the map the passages of a cave with several levels lie over each other; here they can be turned.
 * The window is destroyed when it closes, because a viewer holds one of the browser's few drawing
 * contexts.
 */
export default function KarstModelModal({
  drawing,
  surveyModelId,
  onClose,
}: {
  drawing: KarstDrawing;
  surveyModelId: string;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { data: models, isPending } = useSurveyModels(drawing.caveId);
  const model = models?.find((entry) => entry.id === surveyModelId);
  const [figure, setFigure] = useState<KarstDrawingFigure>('value');

  const [coloured, setColoured] = useState<number | null>(null);

  const legColours = useMemo(
    () => ({
      dashed: drawing.kind === 'passage-size-estimate',
      // A leg without a figure is left to the viewer, which draws it as something not selected.
      legs: drawing.legs.flatMap((leg) => {
        const value = leg[figure] ?? null;
        if (!leg.from || !leg.to || value === null || (drawing.kind === 'flow' && value <= 0)) return [];
        return [{ from: leg.from, to: leg.to, color: karstLegColour(drawing.kind, value, drawing.top, karstDrawingPalette.rampOnBlack) }];
      }),
    }),
    [drawing, figure],
  );

  return (
    <Modal
      open
      title={`${t(`map.karstDrawing.title.${drawing.kind}`)} — ${drawing.caveName}`}
      onCancel={onClose}
      footer={null}
      width="min(1200px, 95vw)"
      destroyOnHidden
      data-testid="karst-model"
    >
      <div style={{ maxWidth: 420, marginBottom: 8 }}>
        <KarstDrawingKey drawing={{ ...drawing, figure }} ramp={karstDrawingPalette.rampOnBlack} onFigure={setFigure} />
      </div>
      {coloured === 0 && legColours.legs.length > 0 && (
        <Alert type="warning" showIcon title={t('statistics.analyses.legsNotFound')} style={{ marginBottom: 8 }} data-testid="karst-model-unmatched" />
      )}
      {model && surveyModelReadableByViewer(model) ? (
        <CaveViewPanel fileUrl={model.modelUrl} fileName={viewerFileName(model)} height="65vh" toolbar legColours={legColours} onLegsColoured={setColoured} />
      ) : isPending ? (
        <Spin />
      ) : (
        <Typography.Text type="secondary">{t('statistics.analyses.noModel')}</Typography.Text>
      )}
    </Modal>
  );
}
