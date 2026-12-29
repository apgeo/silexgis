// SPDX-License-Identifier: AGPL-3.0-or-later
import { Checkbox, Flex, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import ScanPlacementControl from '../../pages/caves/ScanPlacementControl.tsx';
import type { ScanSurvey, ScanSurveyObstacle } from '../scene3d/scanSurvey.ts';

const OBSTACLE_KEYS: Record<ScanSurveyObstacle, string> = {
  noLinePlot: 'scene3d.pointCloud.survey.noLinePlot',
  notPlaced: 'scene3d.pointCloud.survey.notPlaced',
  heightsRelative: 'scene3d.pointCloud.survey.heightsRelative',
};

/**
 * The survey's part of the scan viewer's bar: the box that shows and hides it, which of the cave's
 * surveys it is when there are several, the station last clicked — or, when nothing can be drawn,
 * the sentence that says why, with the way to put it right for somebody who may.
 */
export default function ScanSurveyControls({ survey, caveId }: { survey: ScanSurvey; caveId: string }) {
  const { t } = useTranslation();
  const { choice, read, shown, picked } = survey;
  if (!choice) {
    return null;
  }
  const { scan, lines, line, obstacle } = choice;
  return (
    <Flex gap={8} align="center" wrap data-testid="scan-survey">
      {obstacle === undefined && (
        <Checkbox
          checked={shown}
          disabled={read.data === undefined}
          onChange={(event) => survey.setShown(event.target.checked)}
          data-testid="scan-survey-show"
        >
          {t('scene3d.pointCloud.survey.show')}
        </Checkbox>
      )}
      {lines.length > 1 && (
        <Select
          size="small"
          value={line?.id}
          onChange={survey.choose}
          options={lines.map((model) => ({
            value: model.id,
            label: model.isCurrent ? t('scene3d.pointCloud.survey.current', { name: model.name }) : model.name,
          }))}
          popupMatchSelectWidth={false}
          style={{ maxWidth: 260 }}
          aria-label={t('scene3d.pointCloud.survey.which')}
          data-testid="scan-survey-line"
        />
      )}
      {obstacle !== undefined && (
        <Typography.Text type="secondary" data-testid="scan-survey-obstacle">
          {t(OBSTACLE_KEYS[obstacle])}
        </Typography.Text>
      )}
      {obstacle === 'notPlaced' && survey.canPlace && <ScanPlacementControl model={scan} caveId={caveId} canEdit />}
      {obstacle === undefined && read.isError && (
        <Typography.Text type="danger" data-testid="scan-survey-failed">
          {t('scene3d.pointCloud.survey.failed')}
        </Typography.Text>
      )}
      {obstacle === undefined && read.data?.truncated === true && (
        <Typography.Text type="warning" data-testid="scan-survey-truncated">
          {t('scene3d.pointCloud.survey.truncated')}
        </Typography.Text>
      )}
      {picked !== undefined && shown && (
        <Typography.Text data-testid="scan-survey-station" aria-live="polite">
          {t('scene3d.pointCloud.survey.station', { station: picked })}
        </Typography.Text>
      )}
    </Flex>
  );
}
