// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import { Alert, Card, Flex, Spin, Typography, theme } from 'antd';
import Button from '../components/Button.tsx';
import Map from 'ol/Map';
import View from 'ol/View';
import type { FeatureLike } from 'ol/Feature';
import type Point from 'ol/geom/Point';
import { fromLonLat, transformExtent } from 'ol/proj';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router-dom';
import { isSettledRefusal } from '../api/client.ts';
import { fetchSharedView } from '../api/hooks.ts';
import { backgroundLayerFor } from '../map/baseLayers.ts';
import { createSharedViewLayers } from '../map/sharedViewLayers.ts';
import { setEntranceSymbols } from '../map/entranceSymbols.ts';
import { FONT_SIZE } from '../theme.ts';

/** What a click on the shared map shows: a public name. */
interface Picked {
  name: string | null;
}

/**
 * Anonymous read-only page for a shared map view: the view's camera over the background it was
 * saved with, and the public cave entrances and surface features it had switched on.
 *
 * Everything drawn here comes from the link's own routes, which answer for nobody in particular:
 * rows that are themselves at the widest visibility level and that nothing protects, inside the
 * view's own area, with no identifiers. A protected cave or feature never reaches the page, not even
 * approximately, so every position drawn is where the record is. The page adds nothing to that and
 * has nothing to withhold — a click shows the name the server sent. The map is held inside the area the server names, so its reader meets the edge of
 * what was shared rather than data stopping for no reason they can see.
 */
export default function SharedViewPage() {
  const { t, i18n } = useTranslation();
  const { token: colors } = theme.useToken();
  // A vector background's labels follow the language the page is read in.
  const language = (i18n.resolvedLanguage ?? i18n.language ?? 'ro').slice(0, 2);
  const { token } = useParams<{ token: string }>();
  const mapTarget = useRef<HTMLDivElement>(null);
  const [name, setName] = useState<string | null>(null);
  // `refused` is the server's settled answer that the link is no good — wrong, revoked or expired,
  // which it does not tell apart and neither does this page. `failed` is everything else: no
  // answer, a server error, a request refused for coming too often, or a map that could not be
  // drawn from what came back. None of those says anything about the link, so it is offered again.
  const [outcome, setOutcome] = useState<'ok' | 'refused' | 'failed'>('ok');
  const [attempt, setAttempt] = useState(0);
  const [noBackground, setNoBackground] = useState(false);
  const [picked, setPicked] = useState<Picked | null>(null);
  const [cluster, setCluster] = useState<number | null>(null);
  // A read of the link's caves or features that failed after the page was up. What was drawn
  // stays, and so must a word that it may be incomplete — a pale map reads as "no caves here".
  const [dataReadFailed, setDataReadFailed] = useState(false);
  const reloadData = useRef<(() => void) | undefined>(undefined);

  useEffect(() => {
    let disposed = false;
    let map: Map | null = null;
    let detach: (() => void) | undefined;

    const boot = async () => {
      let shared: Awaited<ReturnType<typeof fetchSharedView>>;
      try {
        shared = await fetchSharedView(token!);
      } catch (error) {
        if (!disposed) {
          setOutcome(isSettledRefusal(error) ? 'refused' : 'failed');
        }
        return;
      }
      if (disposed) {
        return;
      }
      try {
        setName(shared.name);
        const camera = shared.camera;
        const reach = shared.reach;
        // Before the layers exist, so their first frame already draws the installation's symbol.
        setEntranceSymbols(shared.overlays);
        const data = createSharedViewLayers(token!, shared.overlays, (failed) => {
          if (!disposed) {
            setDataReadFailed(failed);
          }
        });
        reloadData.current = data.reload;
        const dataLayers = new Set<unknown>(data.layers);
        const base = shared.background
          ? backgroundLayerFor({ ...shared.background, isBase: true }, 0, language)
          : null;
        base?.setVisible(true);
        setNoBackground(!base);
        const created = new Map({
          target: mapTarget.current ?? undefined,
          layers: [...(base ? [base] : []), ...data.layers],
          view: new View({
            center: fromLonLat(camera ? [camera.longitude, camera.latitude] : [25.3, 45.7]),
            zoom: camera?.zoom ?? 8,
            ...(reach
              ? {
                  extent: transformExtent([reach.west, reach.south, reach.east, reach.north], 'EPSG:4326', 'EPSG:3857'),
                  minZoom: reach.minZoom,
                }
              : {}),
          }),
        });
        map = created;
        detach = data.attach(created);
        created.on('singleclick', (event) => {
          // Only the link's data answers a click: a vector background's roads and rivers are not
          // what was shared.
          const hit = created.forEachFeatureAtPixel(event.pixel, (feature: FeatureLike) => feature, {
            layerFilter: (layer) => dataLayers.has(layer),
          });
          if (!hit) {
            setPicked(null);
            setCluster(null);
            return;
          }
          if (hit.get('cluster') === true) {
            // A count over a grid cell names nothing to show; it is opened by going closer.
            setPicked(null);
            setCluster(Number(hit.get('count') ?? 0));
            const view = created.getView();
            const geometry = hit.getGeometry() as Point | undefined;
            view.animate({
              center: geometry?.getCoordinates(),
              zoom: Math.min((view.getZoom() ?? 8) + 2, 18),
              duration: 300,
            });
            return;
          }
          setCluster(null);
          setPicked({
            name: (hit.get('name') as string | null | undefined) ?? null,
          });
        });
      } catch {
        if (!disposed) {
          setOutcome('failed');
        }
      }
    };

    void boot();
    return () => {
      disposed = true;
      detach?.();
      map?.setTarget(undefined);
    };
  }, [token, language, attempt]);

  if (outcome === 'refused') {
    return (
      <Flex align="center" justify="center" style={{ height: '100vh' }}>
        <Alert type="warning" showIcon data-testid="shared-view-not-found" title={t('views.sharedNotFound')} />
      </Flex>
    );
  }

  if (outcome === 'failed') {
    return (
      <Flex align="center" justify="center" style={{ height: '100vh' }}>
        <Alert
          type="error"
          showIcon
          data-testid="shared-view-load-failed"
          title={t('common.loadFailed')}
          action={
            <Button
              size="small"
              onClick={() => {
                // Back to the page first, in the same render, so the map's container exists by the
                // time the next attempt's answer builds a map into it.
                setOutcome('ok');
                setAttempt((n) => n + 1);
              }}
            >
              {t('common.retry')}
            </Button>
          }
        />
      </Flex>
    );
  }

  return (
    <Flex vertical style={{ height: '100vh' }}>
      <Flex align="center" style={{ padding: '8px 16px', borderBottom: `1px solid ${colors.colorBorderSecondary}` }}>
        <Typography.Title level={1} className="page-title-5" style={{ margin: 0, flex: 1 }}>
          {name ?? <Spin size="small" />}
        </Typography.Title>
        <Typography.Text type="secondary">{t('app.name')}</Typography.Text>
      </Flex>
      {/* Said on every shared page, whatever it holds: conditional on the data, the sentence
          would itself tell the reader that something protected lies in view. */}
      <Typography.Text
        type="secondary"
        style={{ padding: '4px 16px', fontSize: FONT_SIZE.sm, borderBottom: `1px solid ${colors.colorBorderSecondary}` }}
        data-testid="shared-view-protection-note"
      >
        {t('views.sharedProtectedNote')}
      </Typography.Text>
      {noBackground && <Alert type="info" showIcon banner title={t('views.sharedNoBackground')} />}
      {dataReadFailed && (
        <Alert
          type="warning"
          showIcon
          banner
          closable={{ onClose: () => setDataReadFailed(false) }}
          data-testid="shared-view-data-failed"
          title={t('views.sharedDataFailed')}
          action={
            <Button size="small" onClick={() => reloadData.current?.()}>
              {t('common.retry')}
            </Button>
          }
        />
      )}
      <div style={{ flex: 1, position: 'relative' }}>
        <div ref={mapTarget} style={{ position: 'absolute', inset: 0 }} data-testid="shared-view-map" />
        {(picked || cluster !== null) && (
          <Card
            size="small"
            style={{ position: 'absolute', left: 16, bottom: 16, maxWidth: 'calc(100% - 32px)' }}
            data-testid="shared-view-picked"
          >
            <Flex align="center" gap={8}>
              <Flex vertical style={{ flex: 1 }}>
                {picked && <Typography.Text strong>{picked.name ?? t('views.sharedUnnamed')}</Typography.Text>}
                {cluster !== null && (
                  <Typography.Text>{t('views.sharedClusterHint', { count: cluster })}</Typography.Text>
                )}
              </Flex>
              <Button
                size="small"
                type="text"
                onClick={() => {
                  setPicked(null);
                  setCluster(null);
                }}
              >
                {t('views.sharedClose')}
              </Button>
            </Flex>
          </Card>
        )}
      </div>
    </Flex>
  );
}
