// SPDX-License-Identifier: AGPL-3.0-or-later
import { Flex, Segmented, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { SurveyViewerId } from '../../caveview/surveyViewerHost.ts';
import type { SurveyViewerChoice } from '../../caveview/useSurveyViewerChoice.ts';

/**
 * The switch between the two survey viewers at a place that offers both: nothing at a place that
 * offers one.
 *
 * The viewers are called by their own names in every language — they are the names of two
 * programs — under a label that says what is being chosen. Where there is room the label is
 * written beside the switch; where there is not (a window's tab bar, a pane's header) it is the
 * switch's accessible name only.
 */
export default function SurveyViewerSwitch({
  choice,
  labelled = false,
}: {
  choice: SurveyViewerChoice;
  /** Whether "3D viewer" is written beside the switch. */
  labelled?: boolean;
}) {
  const { t } = useTranslation();
  if (choice.offered.length < 2) {
    return null;
  }
  const names: Record<SurveyViewerId, string> = {
    caveview: t('caveview.viewer.names.caveview'),
    lochviewer: t('caveview.viewer.names.lochviewer'),
  };
  const control = (
    <Segmented<SurveyViewerId>
      size="small"
      data-testid="survey-viewer-switch"
      aria-label={t('caveview.viewer.label')}
      value={choice.viewer}
      onChange={(next) => choice.choose(next)}
      options={choice.offered.map((viewer) => ({ value: viewer, label: names[viewer] }))}
    />
  );
  return labelled ? (
    <Flex gap={8} align="center" wrap>
      <Typography.Text type="secondary">{t('caveview.viewer.label')}</Typography.Text>
      {control}
    </Flex>
  ) : (
    control
  );
}
