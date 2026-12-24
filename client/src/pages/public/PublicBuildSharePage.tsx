// SPDX-License-Identifier: AGPL-3.0-or-later
import { DownloadOutlined } from '@ant-design/icons';
import { Alert, Card, Flex, Skeleton, Typography } from 'antd';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router-dom';
import Button from '../../components/Button.tsx';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import { isUnknownPublicLink } from '../../api/hooks.ts';
import { usePublicBuildShare } from '../../api/hooks/pipelineShares.ts';
import { DOWNLOAD_BUTTON } from '../../theme.ts';

/**
 * The page behind a public share of a repository's published files, for somebody who was handed the
 * address and holds no account: the share's title and text, the caves' names, and each file with
 * its release and a plain download link.
 *
 * Everything shown is text as the person who made the share typed it — never markup. There is no
 * viewer, no preview and no map, and the page says nothing about protection: the server can only
 * check the caves the repository is linked to, not what the drawings show, so a sentence promising
 * that protected caves are never shared here would be a guarantee nobody can give.
 *
 * Every refusal — a wrong address, a withdrawn or ended share, one closed for any reason — is
 * answered by the server exactly as an address that never existed, and the page says the same thing
 * for all of them. While it is open the page asks the browser to send no referrer, so following a
 * link out of it does not hand the share's address to another site.
 */
export default function PublicBuildSharePage() {
  const { t, i18n } = useTranslation();
  const { token } = useParams<{ token: string }>();
  const { data: share, isPending, error, refetch } = usePublicBuildShare(token);
  useNoReferrer();

  if (isPending && !error) {
    return (
      <div style={{ padding: 24, maxWidth: 900, margin: '0 auto' }}>
        <Skeleton active paragraph={{ rows: 4 }} />
      </div>
    );
  }

  if (error || !share) {
    const unknown = isUnknownPublicLink(error);
    return (
      <div style={{ padding: 24, maxWidth: 900, margin: '0 auto' }}>
        <Alert
          type={unknown ? 'warning' : 'error'}
          showIcon
          data-testid="public-build-share-unavailable"
          title={unknown ? t('publicBuilds.notFound') : t('publicBuilds.loadFailed')}
          action={unknown ? undefined : <Button onClick={() => void refetch()}>{t('common.retry')}</Button>}
        />
      </div>
    );
  }

  const date = (value: string) => new Date(value).toLocaleDateString(i18n.language);
  return (
    <div style={{ padding: 24, maxWidth: 900, margin: '0 auto' }} data-testid="public-build-share">
      <Flex vertical gap={16}>
        <Flex vertical gap={4}>
          <Typography.Title level={1} className="page-title-3" style={{ margin: 0 }} data-testid="public-build-share-title">
            {share.title}
          </Typography.Title>
          {share.caves.length > 0 && (
            <Typography.Text type="secondary" data-testid="public-build-share-caves">
              {t('publicBuilds.caves', { caves: share.caves.join(', '), interpolation: { escapeValue: false } })}
            </Typography.Text>
          )}
          {share.expiresAt && (
            <Typography.Text type="secondary" data-testid="public-build-share-ends">
              {t('publicBuilds.ends', { date: date(share.expiresAt) })}
            </Typography.Text>
          )}
        </Flex>
        {share.text && (
          <Typography.Paragraph style={{ whiteSpace: 'pre-wrap', margin: 0 }} data-testid="public-build-share-text">
            {share.text}
          </Typography.Paragraph>
        )}
        <Card size="small">
          <Flex vertical gap={12}>
            {share.items.map((item) => (
              <Flex key={item.slug} align="center" justify="space-between" gap={12} wrap data-testid={`public-build-share-item-${item.slug}`}>
                <Flex vertical>
                  <Typography.Text strong>{item.label}</Typography.Text>
                  <Typography.Text type="secondary">
                    {`${formatSize(item.sizeBytes, i18n.language)} · ${t('publicBuilds.released', {
                      n: item.releaseNumber,
                      date: date(item.publishedAt),
                    })}`}
                  </Typography.Text>
                </Flex>
                <Button
                  href={item.url}
                  rel="noopener noreferrer"
                  download={item.fileName}
                  icon={<DownloadOutlined />}
                  {...DOWNLOAD_BUTTON}
                  data-testid={`public-build-share-download-${item.slug}`}
                >
                  {t('publicBuilds.download')}
                </Button>
              </Flex>
            ))}
          </Flex>
        </Card>
      </Flex>
    </div>
  );
}

/** Asks the browser to send no referrer from this page, for as long as it is shown. */
function useNoReferrer() {
  useEffect(() => {
    const meta = document.createElement('meta');
    meta.name = 'referrer';
    meta.content = 'no-referrer';
    document.head.appendChild(meta);
    return () => meta.remove();
  }, []);
}
