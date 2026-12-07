// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import { Alert, Flex, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import type { ViewerModel } from '../../api/hooks.ts';
import { dankezErrorCode, dankezViewerFailure, loadDankezCaveView } from '../../caveview/loadDankezCaveView.ts';
import type { Controller } from '../../caveview/lochviewer';
import { modelDeliveryIdentity } from '../../caveview/modelDelivery.ts';
import { createSecondViewerHost, secondViewerWindowOptions } from '../../caveview/secondViewerHost.ts';
import { downloadSurveyFile } from '../../caveview/surveyFileDownload.ts';
import type { SurveyViewerHost, SurveyViewerResume } from '../../caveview/surveyViewerHost.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import { caveViewerFailure, caveViewerFailureMessage, type CaveViewerFailure } from '../../caveview/viewerLifecycle.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import { resolveDark } from '../../theme.ts';

type Status =
  | { kind: 'loading' }
  | { kind: 'loaded'; resumed: boolean }
  /** The viewer reported no whole interface to show: it is not the viewer this window is for. */
  | { kind: 'cannotShow' }
  | { kind: 'failed'; failure: CaveViewerFailure; code?: string };

/**
 * The second viewer's whole interface — its panels, its toolbars, its own fullscreen — filling the
 * element it is given, in a window opened for it from a place that shows the 3D view alone or with
 * the viewer's small strip.
 *
 * The survey is read here, by the signed address the page was answered with, exactly as at the
 * places: the viewer is handed the bytes and never learns where they came from. `resume` is where
 * the reader was in the window that opened this one; with none, the model opens at its own view.
 *
 * Unlike the places, nothing here is linked, pinned or listed: the window is for looking, with
 * every tool the viewer has, and the page it was opened from keeps the work.
 */
export default function SecondViewerWindow({
  model,
  resume,
}: {
  model: ViewerModel;
  /** Settles once: the state handed over, or null. Awaited only after the file has started downloading. */
  resume: Promise<SurveyViewerResume | null>;
}) {
  const { t, i18n } = useTranslation();
  const mountRef = useRef<HTMLDivElement>(null);
  const hostRef = useRef<SurveyViewerHost | null>(null);
  const [status, setStatus] = useState<Status>({ kind: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const dark = useUiPrefsStore((state) => resolveDark(state.appearance.theme));
  const setupRef = useRef({ language: i18n.language, dark });
  setupRef.current = { language: i18n.language, dark };

  const fileName = viewerFileName(model);
  // The address is signed again every few minutes; a new signature is no reason to read the file again.
  const fileIdentity = modelDeliveryIdentity(model.modelUrl);
  const modelUrlRef = useRef(model.modelUrl);
  modelUrlRef.current = model.modelUrl;

  useEffect(() => {
    const element = mountRef.current;
    if (element === null) {
      return;
    }
    let stopped = false;
    let controller: Controller | null = null;
    let host: SurveyViewerHost | null = null;
    setStatus({ kind: 'loading' });
    const fail = (failure: CaveViewerFailure, code?: string) => {
      if (!stopped) setStatus({ kind: 'failed', failure, code });
    };

    const download = new AbortController();
    const bytes = downloadSurveyFile(modelUrlRef.current, { signal: download.signal }).then((blob) => blob.arrayBuffer());
    bytes.catch(() => {});

    (async () => {
      let library;
      try {
        library = await loadDankezCaveView();
      } catch {
        fail({ kind: 'viewer' });
        return;
      }
      if (stopped) return;
      const setup = setupRef.current;
      try {
        controller = library.mount(
          element,
          secondViewerWindowOptions({ language: setup.language, theme: setup.dark ? 'dark' : 'light' }),
        );
      } catch (error) {
        fail({ kind: 'viewer' }, dankezErrorCode(error));
        return;
      }
      let ready;
      try {
        ready = await controller.whenReady();
      } catch (error) {
        const code = dankezErrorCode(error);
        fail(dankezViewerFailure(code) ?? { kind: 'viewer' }, code);
        return;
      }
      if (stopped) return;
      host = createSecondViewerHost(controller, ready);
      if (!host.features().has('fullView')) {
        host.destroy();
        host = null;
        controller = null;
        setStatus({ kind: 'cannotShow' });
        return;
      }
      hostRef.current = host;
      host.setLanguage(setupRef.current.language);
      host.on('failed', ({ failure }) => fail(failure));

      let read: ArrayBuffer;
      try {
        read = await bytes;
      } catch (error) {
        if (!stopped) fail(caveViewerFailure(error));
        return;
      }
      const handed = await resume;
      if (stopped) return;
      const opened = await host.open({ name: fileName, bytes: read }, handed ?? undefined);
      if (stopped) return;
      if (!opened.ok) {
        if (opened.failure !== null) fail(opened.failure);
        return;
      }
      setStatus({ kind: 'loaded', resumed: handed !== null });
    })();

    return () => {
      stopped = true;
      download.abort();
      if (host !== null) {
        host.destroy();
      } else {
        controller?.destroy();
      }
      hostRef.current = null;
    };
  }, [fileIdentity, fileName, attempt, resume]);

  const loaded = status.kind === 'loaded';
  // The reader's language and the application's light or dark, followed while the window is open.
  useEffect(() => {
    hostRef.current?.setLanguage(i18n.language);
  }, [i18n.language, loaded]);
  useEffect(() => {
    hostRef.current?.setTheme(dark ? 'dark' : 'light');
  }, [dark, loaded]);

  return (
    <div
      data-testid="survey-viewer-window"
      data-status={status.kind}
      data-resumed={loaded ? String(status.resumed) : undefined}
      data-error-code={status.kind === 'failed' ? status.code : undefined}
      style={{ position: 'relative', height: '100%', display: 'flex', flexDirection: 'column' }}
    >
      {status.kind === 'loading' && (
        <Flex
          vertical
          align="center"
          gap={8}
          style={{ position: 'absolute', insetInline: 0, top: 96, zIndex: 1 }}
          data-testid="survey-viewer-window-loading"
        >
          <Spin />
          <Typography.Text type="secondary">{t('caveview.viewer.window.loading')}</Typography.Text>
        </Flex>
      )}
      {status.kind === 'failed' && (
        <Alert
          type="error"
          showIcon
          style={{ margin: 16 }}
          title={t('caveview.loadError')}
          description={caveViewerFailureMessage(status.failure, t)}
          action={
            <Button size="small" onClick={() => setAttempt((count) => count + 1)} data-testid="survey-viewer-window-retry">
              {t('caveview.tryAgain')}
            </Button>
          }
        />
      )}
      {status.kind === 'cannotShow' && (
        <Alert type="warning" showIcon style={{ margin: 16 }} title={t('caveview.viewer.window.cannotShow')} />
      )}
      <div
        ref={mountRef}
        data-testid="second-viewer-library"
        role="region"
        aria-label={t('caveview.viewer.names.lochviewer')}
        style={{
          flex: 1,
          minHeight: 0,
          position: 'relative',
          display: status.kind === 'failed' || status.kind === 'cannotShow' ? 'none' : undefined,
        }}
      />
    </div>
  );
}
