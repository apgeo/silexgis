// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Flex, Modal, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { PipelineWorkerToken } from '../../../api/hooks/pipelineWorkers.ts';
import Button from '../../Button.tsx';
import './WorkerTokenDialog.css';

const COMPOSE = 'docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker';

/** Reads the token from the terminal, so that it is on no command line and in no shell history. */
const WRITE_TOKEN = "sudo sh -c 'umask 077 && cat > deploy/worker-token && chown 1654:1654 deploy/worker-token'";

/** The worker's settings file, with this installation's address in it; the secret is made on the worker's machine. */
function writeSettings(serverUrl: string): string {
  return [
    'cat > deploy/.env.worker <<END',
    `SILEXGIS__Worker__Server=${serverUrl}`,
    'SILEXGIS__SurveyCompiler__Mode=service',
    'SILEXGIS__SurveyCompiler__ServiceSecret=$(openssl rand -hex 32)',
    'END',
  ].join('\n');
}

function Command({ label, text, testId }: { label: string; text: string; testId: string }) {
  return (
    <Flex vertical gap={4}>
      <Typography.Text type="secondary">{label}</Typography.Text>
      <Flex align="start" gap={8}>
        {/* A command is copied as it stands and is never broken: it scrolls inside its own box, which
            takes the focus so that it can be scrolled from the keyboard. */}
        <pre className="pipeline-worker-command" tabIndex={0} role="group" aria-label={label} data-testid={testId}>
          {text}
        </pre>
        <Typography.Text copyable={{ text }} />
      </Flex>
    </Flex>
  );
}

/**
 * A build worker's token, shown this once, with what to do with it on the worker's machine: the
 * installation guide's commands for a new machine, or for one that only gets a new token.
 *
 * Mounted only while it is open, by whoever holds the token: closing it is what forgets it. It is
 * closed by its button alone, since a stray click beside it would cost a new token.
 */
export default function WorkerTokenDialog({
  issued,
  renewed,
  serverUrl,
  onClose,
}: {
  issued: PipelineWorkerToken;
  /** The machine is set up already and gets a new token in place of its old one. */
  renewed: boolean;
  serverUrl: string;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  return (
    <Modal
      open
      width={760}
      title={t('pipelineWorkers.token.title', { name: issued.worker.name })}
      mask={{ closable: false }}
      keyboard={false}
      closable={false}
      footer={
        <Button type="primary" onClick={onClose} data-testid="pipeline-worker-token-close">
          {t('pipelineWorkers.token.done')}
        </Button>
      }
    >
      <Flex vertical gap={12}>
        <Alert type="warning" showIcon title={t('pipelineWorkers.token.once')} />
        <Typography.Text code copyable={{ text: issued.token }} style={{ wordBreak: 'break-all' }} data-testid="pipeline-worker-token">
          {issued.token}
        </Typography.Text>
        <Typography.Text>{renewed ? t('pipelineWorkers.token.whereRenewed') : t('pipelineWorkers.token.where')}</Typography.Text>
        <Command label={t('pipelineWorkers.token.writeToken')} text={WRITE_TOKEN} testId="pipeline-worker-command-token" />
        {renewed ? (
          <Command
            label={t('pipelineWorkers.token.restart')}
            text={`${COMPOSE} restart worker`}
            testId="pipeline-worker-command-restart"
          />
        ) : (
          <>
            <Command label={t('pipelineWorkers.token.writeSettings')} text={writeSettings(serverUrl)} testId="pipeline-worker-command-settings" />
            <Command label={t('pipelineWorkers.token.start')} text={`${COMPOSE} up -d --build`} testId="pipeline-worker-command-start" />
          </>
        )}
        <Command label={t('pipelineWorkers.token.check')} text={`${COMPOSE} exec worker silexgis-worker check`} testId="pipeline-worker-command-check" />
      </Flex>
    </Modal>
  );
}
