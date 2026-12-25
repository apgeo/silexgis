// SPDX-License-Identifier: AGPL-3.0-or-later
import { Checkbox, Modal, Typography, type ButtonProps } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

/**
 * Asks before a build worker is withdrawn, and whether what it built is to stop standing in for
 * later builds. That costs every such build a compile, so it is asked for and never assumed.
 */
export default function WithdrawWorkerDialog({
  name,
  withdrawing,
  onWithdraw,
  onClose,
}: {
  name: string;
  withdrawing: boolean;
  onWithdraw: (stopReuse: boolean) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [stopReuse, setStopReuse] = useState(false);
  return (
    <Modal
      open
      title={t('pipelineWorkers.withdraw.title', { name })}
      onCancel={onClose}
      onOk={() => onWithdraw(stopReuse)}
      okText={t('pipelineWorkers.withdraw.ok')}
      okButtonProps={{ danger: true, 'data-testid': 'pipeline-worker-withdraw-confirm' } as ButtonProps}
      cancelText={t('common.cancel')}
      confirmLoading={withdrawing}
    >
      <Typography.Paragraph>{t('pipelineWorkers.withdraw.explanation')}</Typography.Paragraph>
      <Checkbox
        checked={stopReuse}
        onChange={(event) => setStopReuse(event.target.checked)}
        data-testid="pipeline-worker-withdraw-stop-reuse"
      >
        {t('pipelineWorkers.withdraw.stopReuse')}
      </Checkbox>
    </Modal>
  );
}
