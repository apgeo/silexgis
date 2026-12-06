// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import { Alert, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import type { ViewerModel } from '../../api/hooks.ts';
import type { Controller, ReadyInfo } from '../../caveview/lochviewer';
import {
  dankezErrorCode,
  dankezViewerFailure,
  dankezViewerLanguage,
  loadDankezCaveView,
} from '../../caveview/loadDankezCaveView.ts';
import { modelDeliveryIdentity } from '../../caveview/modelDelivery.ts';
import { downloadSurveyFile } from '../../caveview/surveyFileDownload.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import {
  caveViewerFailure,
  caveViewerFailureMessage,
  type CaveViewerFailure,
} from '../../caveview/viewerLifecycle.ts';

interface DankezCaveViewPanelProps {
  model: ViewerModel;
  /** A CSS height: the viewer fills its element and draws nothing in one without a height. */
  height: string;
}

type Status =
  | { kind: 'loading' }
  | { kind: 'loaded'; stations: number }
  /** Worded when shown, so a language switch rewords it. `code` is the viewer's, when it was its. */
  | { kind: 'failed'; failure: CaveViewerFailure; code?: string };

/**
 * The same survey in dankez-caveview (LochViewer), a second viewer on trial beside the embedded
 * one, mounted in this page as a library.
 *
 * It brings its own React and its own three.js and draws inside a shadow root of the element below,
 * so neither this application's styles nor its own reach across. It is shown as the 3D view alone:
 * the model turned, moved and zoomed by hand, with its compass, scale and colour legend. Its whole
 * interface is not offered in this page until it speaks Romanian — it is a page of words in English
 * — and its small strip of controls, the counterpart of the embedded viewer's toolbar, is not built
 * yet. Its own file controls are off either way: the model on screen is the one this page shows.
 *
 * <b>The viewer is handed the file's bytes, never its address.</b> A survey file is read by a signed
 * address whose token is the whole of its protection, so this panel reads it — through the same
 * shared download every viewer of the page uses — and the viewer never learns where it came from.
 *
 * The caller mounts this only while its tab is shown, and taking it down ends the viewer and gives
 * its drawing context back at once: the page may hold only a few, and the embedded viewer and any
 * map on the page draw from the same budget.
 */
export default function DankezCaveViewPanel({ model, height }: DankezCaveViewPanelProps) {
  const { t, i18n } = useTranslation();
  const mountRef = useRef<HTMLDivElement>(null);
  const controllerRef = useRef<Controller | null>(null);
  const readyRef = useRef<ReadyInfo | null>(null);
  const [status, setStatus] = useState<Status>({ kind: 'loading' });
  const [station, setStation] = useState<string | null>(null);
  const fileName = viewerFileName(model);
  // Keyed on the file, not on its address: whatever lists the survey signs the address again every
  // few minutes, and a new signature is no reason to take the viewer down and read the file again.
  const fileIdentity = modelDeliveryIdentity(model.modelUrl);
  const modelUrlRef = useRef(model.modelUrl);
  modelUrlRef.current = model.modelUrl;
  const languageRef = useRef(i18n.language);
  languageRef.current = i18n.language;
  // Bumped by "Try again", and by a new signature arriving while the last read had failed: a read
  // that failed because its address lapsed, or because the connection dropped, is not final.
  const [attempt, setAttempt] = useState(0);
  const failedRef = useRef(false);
  useEffect(() => {
    if (failedRef.current) {
      setAttempt((count) => count + 1);
    }
  }, [model.modelUrl]);

  useEffect(() => {
    const element = mountRef.current;
    if (element === null) {
      return;
    }
    let stopped = false;
    failedRef.current = false;
    setStatus({ kind: 'loading' });
    setStation(null);
    const fail = (failure: CaveViewerFailure, code?: string) => {
      if (!stopped) {
        failedRef.current = true;
        setStatus({ kind: 'failed', failure, code });
      }
    };
    const failWith = (code: string | undefined) => {
      const failure = dankezViewerFailure(code);
      if (failure !== null) fail(failure, code);
    };

    // Read while the library loads: the two do not wait on each other.
    const download = new AbortController();
    const bytes = downloadSurveyFile(modelUrlRef.current, { signal: download.signal }).then((blob) =>
      blob.arrayBuffer(),
    );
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
      let controller: Controller;
      try {
        controller = library.mount(element, {
          chrome: 'none',
          language: dankezViewerLanguage(languageRef.current, null),
          fileControls: false,
        });
      } catch (error) {
        fail({ kind: 'viewer' }, dankezErrorCode(error));
        return;
      }
      controllerRef.current = controller;
      controller.on('ready', (info) => {
        readyRef.current = info;
        // Now that it has said which languages it has, the nearest of them to the reader's.
        controller.setLanguage(dankezViewerLanguage(languageRef.current, info.languages));
      });
      // Failures of an open arrive here as well as from its promise; this is also where those
      // that come later arrive — a drawing context taken away while the model is shown.
      controller.on('error', (info) => failWith(info.code));
      controller.on('station', (pick) => {
        if (!stopped) setStation(pick.qualifiedName ?? pick.name);
      });

      let read: ArrayBuffer;
      try {
        read = await bytes;
      } catch (error) {
        if (!stopped) fail(caveViewerFailure(error));
        return;
      }
      if (stopped) return;
      try {
        const loaded = await controller.open({ name: fileName, bytes: read });
        if (!stopped) setStatus({ kind: 'loaded', stations: loaded.stations });
      } catch (error) {
        failWith(dankezErrorCode(error));
      }
    })();

    return () => {
      stopped = true;
      download.abort();
      controllerRef.current?.destroy();
      controllerRef.current = null;
      readyRef.current = null;
    };
  }, [fileIdentity, fileName, attempt]);

  // The reader's language, followed while the viewer is shown.
  useEffect(() => {
    controllerRef.current?.setLanguage(dankezViewerLanguage(i18n.language, readyRef.current?.languages ?? null));
  }, [i18n.language]);

  // The viewer watches its element itself; told at once as well, so a page that lays itself out
  // again does not show one frame drawn at the old size.
  useEffect(() => {
    const element = mountRef.current;
    if (element === null) {
      return;
    }
    const observer = new ResizeObserver(() => controllerRef.current?.resize());
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const statusText =
    status.kind === 'loading'
      ? t('caveview.dankezCaveView.sending')
      : status.kind === 'loaded'
        ? t('caveview.dankezCaveView.loaded', { count: status.stations })
        : caveViewerFailureMessage(status.failure, t);

  return (
    <Flex vertical gap="small" data-testid="dankez-caveview-panel">
      <Alert type="warning" showIcon title={t('caveview.dankezCaveView.inPageNotice')} />
      <Flex gap="middle" wrap align="center">
        <Typography.Text
          type={status.kind === 'failed' ? 'danger' : 'secondary'}
          data-testid="dankez-caveview-status"
          data-status={status.kind}
          data-error-code={status.kind === 'failed' ? status.code : undefined}
        >
          {statusText}
        </Typography.Text>
        {status.kind === 'failed' && (
          <Button size="small" onClick={() => setAttempt((count) => count + 1)}>
            {t('caveview.tryAgain')}
          </Button>
        )}
        {station !== null && (
          <Typography.Text data-testid="dankez-caveview-station">
            {t('caveview.dankezCaveView.station', { name: station })}
          </Typography.Text>
        )}
      </Flex>
      <div
        ref={mountRef}
        data-testid="dankez-caveview-library"
        role="region"
        aria-label={t('caveview.dankezCaveView.tab')}
        style={{ width: '100%', height, position: 'relative' }}
      />
    </Flex>
  );
}
