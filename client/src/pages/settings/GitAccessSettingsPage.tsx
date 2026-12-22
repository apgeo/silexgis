// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState, type HTMLAttributes } from 'react';
import { Alert, App, Card, Descriptions, Empty, Flex, Form, Input, Modal, Popconfirm, Radio, Select, Skeleton, Table, Tag, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { useTranslation } from 'react-i18next';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import {
  gitTokenLifetimeChoices,
  useCloseGitAccount,
  useCreateGitAccount,
  useCreateGitToken,
  useGitAccess,
  useGitTokens,
  useRevokeGitToken,
  type GitAccess,
  type GitAccountState,
  type GitCollaboration,
  type GitToken,
  type GitTokenAccess,
  type GitTokenCreated,
} from '../../api/hooks.ts';
import { gitAccessProblemMessage } from '../../components/gitAccess/gitAccessProblems.ts';

/** The longest label the server keeps for a token. */
const TOKEN_NAME_MAX_LENGTH = 100;

const STATE_KEYS: Record<GitAccountState, string> = {
  pending: 'gitAccess.states.pending',
  active: 'gitAccess.states.active',
  closing: 'gitAccess.states.closing',
};

const STATE_COLOURS: Record<GitAccountState, string | undefined> = {
  pending: 'processing',
  active: 'green',
  closing: 'warning',
};

const TOKEN_ACCESS_KEYS: Record<GitTokenAccess, string> = {
  read: 'gitAccess.access.read',
  write: 'gitAccess.access.write',
};

/** What a person may do with a repository, in words: reading, or reading and pushing. */
function collaborationKey(access: GitCollaboration): string {
  return access === 'read' || access === 'none' ? TOKEN_ACCESS_KEYS.read : TOKEN_ACCESS_KEYS.write;
}

/**
 * The account's place on the installation's own git server: a git account asked for by the person,
 * the repositories it can reach, and the tokens a git program signs in with.
 *
 * Shown only where the installation has a git server; the settings menu leaves the section out
 * elsewhere, and this page says so if reached by its address.
 *
 * There is no password here, on purpose. A password on the git server would be a second git
 * credential with no end date, would open its pages without SilexGIS's second factor, and would let
 * its holder make tokens nobody here hears of — so the account's password is random and known to
 * nobody, and a git program signs in with a token made on this page. A token's text is answered
 * once, in the creating response: it lives in this page's state until the dialog is closed, and is
 * never put in the query cache.
 */
export default function GitAccessSettingsPage() {
  const { t } = useTranslation();
  const access = useGitAccess();

  if (access.isPending) {
    return <Skeleton active paragraph={{ rows: 4 }} />;
  }
  if (access.isError) {
    return (
      <ReadFailedAlert
        isError
        error={access.error}
        held={false}
        onRetry={() => access.refetch()}
        title={t('gitAccess.loadFailed')}
      />
    );
  }
  if (!access.data.enabled) {
    return <Alert type="info" showIcon title={t('gitAccess.off')} data-testid="git-access-off" />;
  }

  return (
    <Flex vertical gap={16} data-testid="git-access-page">
      {!access.data.reachable && (
        <Alert type="warning" showIcon title={t('gitAccess.unreachable')} data-testid="git-access-unreachable" />
      )}
      {access.data.account ? <AccountView access={access.data} /> : <NoAccount access={access.data} />}
    </Flex>
  );
}

function NoAccount({ access }: { access: GitAccess }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const create = useCreateGitAccount();
  const [form] = Form.useForm<{ username: string }>();

  const submit = async ({ username }: { username: string }) => {
    try {
      await create.mutateAsync(username.trim());
      message.success(t('gitAccess.created'));
    } catch (error) {
      message.error(gitAccessProblemMessage(error, t));
    }
  };

  return (
    <Card size="small" title={t('gitAccess.title')}>
      <Flex vertical gap={12}>
        <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
          {t('gitAccess.intro')}
        </Typography.Paragraph>
        <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
          {t('gitAccess.noPages')}
        </Typography.Paragraph>
        <Form<{ username: string }>
          form={form}
          layout="vertical"
          initialValues={{ username: access.proposedUsername }}
          onFinish={(values) => void submit(values)}
          data-testid="git-account-form"
        >
          <Form.Item
            name="username"
            label={t('gitAccess.username')}
            extra={t('gitAccess.usernameFixed')}
            rules={[{ required: true, whitespace: true, message: t('gitAccess.usernameRequired') }]}
          >
            <Input maxLength={40} autoComplete="off" style={{ maxWidth: 320 }} data-testid="git-account-username" />
          </Form.Item>
          <Button type="primary" htmlType="submit" loading={create.isPending} disabled={!access.reachable} data-testid="git-account-create">
            {t('gitAccess.create')}
          </Button>
        </Form>
      </Flex>
    </Card>
  );
}

function AccountView({ access }: { access: GitAccess }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const close = useCloseGitAccount();
  const account = access.account!;
  const active = account.state === 'active';

  const closeAccount = async () => {
    try {
      await close.mutateAsync();
      message.success(t('gitAccess.closed'));
    } catch (error) {
      message.error(gitAccessProblemMessage(error, t));
    }
  };

  return (
    <>
      <Card
        size="small"
        title={t('gitAccess.account')}
        extra={
          account.state !== 'closing' && (
            <Popconfirm title={t('gitAccess.closeConfirm')} okText={t('gitAccess.close')} okButtonProps={{ danger: true }} onConfirm={() => void closeAccount()}>
              <Button size="small" danger loading={close.isPending} data-testid="git-account-close">
                {t('gitAccess.close')}
              </Button>
            </Popconfirm>
          )
        }
      >
        <Flex vertical gap={12}>
          {account.suspended && <Alert type="warning" showIcon title={t('gitAccess.suspended')} data-testid="git-account-suspended" />}
          <Descriptions size="small" column={1}>
            <Descriptions.Item label={t('gitAccess.username')}>
              <Flex gap={8} align="center" wrap>
                <Typography.Text code data-testid="git-account-name">
                  {account.username}
                </Typography.Text>
                <Tag color={STATE_COLOURS[account.state]} data-testid="git-account-state" data-state={account.state}>
                  {t(STATE_KEYS[account.state])}
                </Tag>
              </Flex>
            </Descriptions.Item>
            {access.publicUrl && (
              <Descriptions.Item label={t('gitAccess.server')}>
                <Typography.Text copyable>{access.publicUrl}</Typography.Text>
              </Descriptions.Item>
            )}
            <Descriptions.Item label={t('gitAccess.createdAt')}>{new Date(account.createdAt).toLocaleDateString(i18n.language)}</Descriptions.Item>
          </Descriptions>
          <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
            {t('gitAccess.noPages')}
          </Typography.Paragraph>
        </Flex>
      </Card>

      <Card size="small" title={t('gitAccess.repositories')}>
        {access.repositories.length === 0 ? (
          <Empty description={t('gitAccess.noRepositories')} image={Empty.PRESENTED_IMAGE_SIMPLE} />
        ) : (
          <Flex vertical gap={12}>
            {access.repositories.map((repository) => (
              <Flex key={repository.name} vertical gap={2} style={{ minWidth: 0 }} data-testid="git-repository-row" data-name={repository.name}>
                <Flex gap={8} align="center" wrap>
                  <Typography.Text strong>{repository.name}</Typography.Text>
                  <Tag data-testid="git-repository-access">{t(collaborationKey(repository.access))}</Tag>
                </Flex>
                <Typography.Text code copyable={{ text: repository.cloneUrl }} data-testid="git-repository-clone-url">
                  {repository.cloneUrl}
                </Typography.Text>
                {repository.pushableBranches.map((branch) => (
                  <Typography.Text key={branch} type="secondary" data-testid="git-repository-push-direct">
                    {t('gitAccess.pushDirect', { branch })}
                  </Typography.Text>
                ))}
              </Flex>
            ))}
          </Flex>
        )}
      </Card>

      {active && <Tokens access={access} />}
    </>
  );
}

function Tokens({ access }: { access: GitAccess }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const tokens = useGitTokens();
  const revoke = useRevokeGitToken();
  const [making, setMaking] = useState(false);

  const revokeToken = async (token: GitToken) => {
    try {
      await revoke.mutateAsync(token.id);
      message.success(t('gitAccess.revoked'));
    } catch (error) {
      message.error(gitAccessProblemMessage(error, t));
    }
  };

  const when = (value: string) => new Date(value).toLocaleDateString(i18n.language);
  const columns: ColumnsType<GitToken> = [
    { title: t('gitAccess.columns.name'), dataIndex: 'name', key: 'name' },
    { title: t('gitAccess.columns.access'), key: 'access', render: (_, token) => t(TOKEN_ACCESS_KEYS[token.access]) },
    { title: t('gitAccess.columns.expires'), key: 'expires', render: (_, token) => when(token.expiresAt) },
    {
      title: t('gitAccess.columns.lastEight'),
      key: 'lastEight',
      render: (_, token) => <Typography.Text code>…{token.lastEight}</Typography.Text>,
    },
    {
      title: <HiddenTitle>{t('a11y.actionsColumn')}</HiddenTitle>,
      key: 'actions',
      render: (_, token) => (
        <Popconfirm
          title={t('gitAccess.revokeConfirm', { name: token.name })}
          okText={t('gitAccess.revoke')}
          onConfirm={() => void revokeToken(token)}
        >
          <Button size="small" danger loading={revoke.isPending && revoke.variables === token.id} data-testid="git-token-revoke">
            {t('gitAccess.revoke')}
          </Button>
        </Popconfirm>
      ),
    },
  ];

  return (
    <Card
      size="small"
      title={t('gitAccess.tokens')}
      extra={
        <Button size="small" type="primary" onClick={() => setMaking(true)} disabled={!tokens.data} data-testid="git-token-new">
          {t('gitAccess.newToken')}
        </Button>
      }
    >
      <ReadFailedAlert isError={tokens.isError} error={tokens.error} held={false} onRetry={() => tokens.refetch()} />
      <Table<GitToken>
        rowKey="id"
        size="small"
        pagination={false}
        scroll={{ x: 'max-content' }}
        loading={tokens.isPending}
        columns={columns}
        dataSource={tokens.data?.tokens ?? []}
        locale={{ emptyText: <Empty description={t('gitAccess.noTokens')} image={Empty.PRESENTED_IMAGE_SIMPLE} /> }}
        onRow={(token) => ({ 'data-testid': 'git-token-row', 'data-name': token.name }) as HTMLAttributes<HTMLElement>}
      />
      {making && tokens.data && (
        <NewTokenDialog
          offered={tokens.data}
          firstRepository={access.repositories[0]?.cloneUrl ?? null}
          onClose={() => setMaking(false)}
        />
      )}
    </Card>
  );
}

/**
 * Makes a token, then shows its text once. Closing the dialog while the text is on screen asks once
 * more, because nothing can show it again: the server keeps only its last eight characters.
 */
function NewTokenDialog({
  offered,
  firstRepository,
  onClose,
}: {
  offered: { offeredDays: number[]; defaultDays: number };
  firstRepository: string | null;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const create = useCreateGitToken();
  const choices = gitTokenLifetimeChoices(offered);
  const [name, setName] = useState('');
  const [tokenAccess, setTokenAccess] = useState<GitTokenAccess>('read');
  const [days, setDays] = useState<number | undefined>(choices.initial);
  const [created, setCreated] = useState<GitTokenCreated | null>(null);
  const trimmed = name.trim();

  const make = async () => {
    try {
      setCreated(await create.mutateAsync({ name: trimmed, access: tokenAccess, expiresInDays: days ?? null }));
    } catch (error) {
      message.error(gitAccessProblemMessage(error, t));
    }
  };

  const leave = () => {
    if (!created) {
      onClose();
      return;
    }
    modal.confirm({
      title: t('gitAccess.tokenLeaveTitle'),
      content: t('gitAccess.tokenLeave'),
      okText: t('common.close'),
      onOk: onClose,
    });
  };

  return (
    <Modal
      open
      title={t('gitAccess.newToken')}
      onCancel={leave}
      mask={{ closable: false }}
      destroyOnHidden
      footer={
        created ? (
          <Button onClick={leave} data-testid="git-token-done">
            {t('common.close')}
          </Button>
        ) : (
          <Flex gap={8} justify="flex-end">
            <Button onClick={onClose}>{t('common.cancel')}</Button>
            <Button
              type="primary"
              loading={create.isPending}
              disabled={trimmed === '' || days === undefined}
              onClick={() => void make()}
              data-testid="git-token-make"
            >
              {t('gitAccess.makeToken')}
            </Button>
          </Flex>
        )
      }
    >
      {created ? (
        <Flex vertical gap={12} data-testid="git-token-created">
          <Alert type="warning" showIcon title={t('gitAccess.tokenOnce')} />
          <Input.TextArea
            readOnly
            value={created.secret}
            autoSize
            aria-label={t('gitAccess.tokens')}
            data-testid="git-token-secret"
            style={{ fontFamily: 'monospace' }}
          />
          <Typography.Text copyable={{ text: created.secret }} type="secondary" data-testid="git-token-copy">
            {t('gitAccess.tokenOnce')}
          </Typography.Text>
          <Typography.Paragraph style={{ margin: 0 }}>{t('gitAccess.cloneWarning')}</Typography.Paragraph>
          {firstRepository && (
            <Flex vertical gap={4}>
              <Typography.Text type="secondary">{t('gitAccess.tokenCloneHint')}</Typography.Text>
              <Typography.Text code copyable data-testid="git-token-clone-line">
                {`git clone ${firstRepository}`}
              </Typography.Text>
            </Flex>
          )}
        </Flex>
      ) : (
        <Form layout="vertical" component={false}>
          <Form.Item label={t('gitAccess.tokenName')} htmlFor="git-token-name">
            <Input
              id="git-token-name"
              value={name}
              maxLength={TOKEN_NAME_MAX_LENGTH}
              placeholder={t('gitAccess.tokenNamePlaceholder')}
              onChange={(event) => setName(event.target.value)}
              data-testid="git-token-name"
            />
          </Form.Item>
          <Form.Item label={t('gitAccess.tokenAccess')}>
            <Radio.Group value={tokenAccess} onChange={(event) => setTokenAccess(event.target.value as GitTokenAccess)} data-testid="git-token-access">
              <Radio value="read">{t(TOKEN_ACCESS_KEYS.read)}</Radio>
              <Radio value="write">{t(TOKEN_ACCESS_KEYS.write)}</Radio>
            </Radio.Group>
          </Form.Item>
          <Form.Item label={t('gitAccess.tokenLifetime')} htmlFor="git-token-lifetime">
            <Select
              id="git-token-lifetime"
              value={days}
              onChange={setDays}
              options={choices.days.map((d) => ({ value: d, label: t('gitAccess.days', { count: d }) }))}
              style={{ maxWidth: 200 }}
            />
          </Form.Item>
          <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
            {t('gitAccess.cloneWarning')}
          </Typography.Paragraph>
        </Form>
      )}
    </Modal>
  );
}
