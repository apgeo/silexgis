// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Tooltip } from 'antd';
import { BellFilled, BellOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import { useCaveWatch, useSetCaveWatch } from '../../api/hooks.ts';

/**
 * The caller's own watch of a cave: "Watch" / "Watching", with a bell. Watching means being told
 * when the cave's map is updated, and nothing more — the button never says who else watches.
 *
 * Nothing is drawn until the server has answered: a switch shown "off" before the answer would be
 * a claim, and one pressed then would act on it. A cave whose watch cannot be read is a cave this
 * reader is not shown, so the button is left out rather than shown broken.
 */
export default function CaveWatchButton({
  caveId,
  size,
  testId = 'cave-watch',
}: {
  caveId: string;
  size?: 'small' | 'middle';
  /** Told apart where the page shows the switch twice: in its header and on the repository card. */
  testId?: string;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data, isError } = useCaveWatch(caveId);
  const setWatch = useSetCaveWatch(caveId);

  if (isError || data === undefined) {
    return null;
  }

  const watching = data.watching;
  const toggle = async () => {
    try {
      await setWatch.mutateAsync(!watching);
    } catch {
      message.error(t('caves.watch.failed'));
    }
  };

  return (
    <Tooltip title={t('caves.watch.help')}>
      <Button
        icon={watching ? <BellFilled /> : <BellOutlined />}
        type={watching ? 'primary' : 'default'}
        ghost={watching}
        aria-pressed={watching}
        size={size}
        onClick={() => void toggle()}
        data-testid={testId}
      >
        {watching ? t('caves.watch.on') : t('caves.watch.off')}
      </Button>
    </Tooltip>
  );
}
