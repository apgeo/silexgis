// SPDX-License-Identifier: AGPL-3.0-or-later
import { CodeSandboxOutlined, DownloadOutlined } from '@ant-design/icons';
import { Alert, Card, Flex, Skeleton, Typography } from 'antd';
import { useEffect, useState, type ComponentType } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router-dom';
import Button from '../../components/Button.tsx';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import { isUnknownPublicLink } from '../../api/hooks.ts';
import { usePublicBuildShare } from '../../api/hooks/pipelineShares.ts';
import { importWithRetry } from '../../codeLoading.ts';
import { supportsWebGl2 } from '../../scene3d/webglSupport.ts';
import { DOWNLOAD_BUTTON } from '../../theme.ts';

/** The files the viewer reads: compiled models of Therion and Survex. */
const SURVEY_MODEL = /\.(lox|3d)$/i;

/** The model being looked at: loading, drawn once its code is here, or a sentence for why it is not. */
interface OpenViewer {
  slug: string;
  fileName?: string;
  Model?: ComponentType<{ token: string; slug: string; fileName: string }>;
  problem?: 'publicBuilds.noWebGl' | 'publicBuilds.viewerFailed';
}

/**
 * The page behind a public share of a repository's published files, for somebody who was handed the
 * address and holds no account: the share's title and text, the caves' names, and each file with
 * its release and a plain download link.
 *
 * Everything shown is text as the person who made the share typed it — never markup. A survey model
 * can be looked at in 3D, one at a time and only when asked: the viewer is a large download, and it
 * starts neither with the page nor on a browser that could not draw it. There is no other preview and no
 * map, and the page says nothing about protection — whether a cave's location is protected is
 * itself something a stranger is not told.
 *
 * A share that keeps one version says which, and says when a newer one exists without leading to it.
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
  const [viewer, setViewer] = useState<OpenViewer | null>(null);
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

  const open3d = async (slug: string, fileName: string) => {
    if (!supportsWebGl2()) {
      setViewer({ slug, problem: 'publicBuilds.noWebGl' });
      return;
    }
    setViewer({ slug });
    try {
      const { default: Model } = await importWithRetry(() => import('../../components/pipelines/share/PublicShareModelViewer.tsx'));
      setViewer((now) => (now?.slug === slug ? { slug, fileName, Model } : now));
    } catch {
      setViewer((now) => (now?.slug === slug ? { slug, problem: 'publicBuilds.viewerFailed' } : now));
    }
  };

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
        {share.fixed && (
          <Alert
            type="info"
            showIcon
            data-testid="public-build-share-fixed"
            title={t('publicBuilds.fixed', { n: share.fixed.releaseNumber, date: date(share.fixed.publishedAt) })}
            description={share.fixed.newerExists ? <span data-testid="public-build-share-newer">{t('publicBuilds.newer')}</span> : undefined}
          />
        )}
        {share.text && (
          <Typography.Paragraph style={{ whiteSpace: 'pre-wrap', margin: 0 }} data-testid="public-build-share-text">
            {share.text}
          </Typography.Paragraph>
        )}
        <Card size="small">
          <Flex vertical gap={12}>
            {share.items.map((item) => (
              <Flex key={item.slug} vertical gap={8}>
                <Flex align="center" justify="space-between" gap={12} wrap data-testid={`public-build-share-item-${item.slug}`}>
                  <Flex vertical>
                    <Typography.Text strong>{item.label}</Typography.Text>
                    <Typography.Text type="secondary">
                      {`${formatSize(item.sizeBytes, i18n.language)} · ${t('publicBuilds.released', {
                        n: item.releaseNumber,
                        date: date(item.publishedAt),
                      })}`}
                    </Typography.Text>
                  </Flex>
                  <Flex gap={8} wrap>
                    {SURVEY_MODEL.test(item.fileName) && (
                      <Button
                        icon={<CodeSandboxOutlined />}
                        aria-expanded={viewer?.slug === item.slug}
                        onClick={() => (viewer?.slug === item.slug ? setViewer(null) : void open3d(item.slug, item.fileName))}
                        data-testid={`public-build-share-view-${item.slug}`}
                      >
                        {t(viewer?.slug === item.slug ? 'publicBuilds.closeViewer' : 'publicBuilds.viewIn3d')}
                      </Button>
                    )}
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
                </Flex>
                {viewer?.slug === item.slug && (
                  <div data-testid={`public-build-share-viewer-${item.slug}`}>
                    {viewer.problem ? (
                      <Alert type="warning" showIcon title={t(viewer.problem)} />
                    ) : viewer.Model ? (
                      <viewer.Model token={token!} slug={item.slug} fileName={viewer.fileName!} />
                    ) : (
                      <Skeleton active paragraph={{ rows: 3 }} />
                    )}
                  </div>
                )}
              </Flex>
            ))}
            {share.archive && (
              <Flex align="center" justify="space-between" gap={12} wrap>
                <Typography.Text type="secondary">
                  {t('publicBuilds.downloadAllHint', { size: formatSize(share.archive.sizeBytes, i18n.language) })}
                </Typography.Text>
                <Button
                  href={share.archive.url}
                  rel="noopener noreferrer"
                  download
                  icon={<DownloadOutlined />}
                  {...DOWNLOAD_BUTTON}
                  data-testid="public-build-share-archive"
                >
                  {t('publicBuilds.downloadAll')}
                </Button>
              </Flex>
            )}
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
