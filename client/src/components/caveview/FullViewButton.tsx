// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Tooltip } from 'antd';
import { SelectOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import type { FullViewOffer } from './SecondViewerPanel.tsx';

/**
 * The button a place showing the 3D view alone draws beside its viewer switch, opening the viewer's
 * whole interface in a window of its own: nothing while the viewer on screen cannot (under
 * CaveView, before a model is drawn, on a page read without an account).
 *
 * The window is opened inside the press, which is the only time a browser opens one unasked.
 */
export default function FullViewButton({ offer }: { offer: FullViewOffer | null }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  if (offer === null) {
    return null;
  }
  const label = t('caveview.viewer.fullView.open');
  return (
    <Tooltip title={label}>
      <Button
        size="small"
        type="text"
        icon={<SelectOutlined />}
        aria-label={label}
        data-testid="survey-viewer-full-view"
        onClick={() => {
          if (!offer.open()) {
            void message.warning(t('caveview.viewer.fullView.blocked'));
          }
        }}
      />
    </Tooltip>
  );
}
