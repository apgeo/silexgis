// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import { Alert, App, Spin, Tooltip, Typography } from 'antd';
import { AppstoreOutlined, ShrinkOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import Button from '../Button.tsx';
import type { ViewerModel } from '../../api/hooks.ts';
import { modelLabelScale } from '../../caveview/labelScale.ts';
import { dankezErrorCode, dankezViewerFailure, loadDankezCaveView } from '../../caveview/loadDankezCaveView.ts';
import type { Controller } from '../../caveview/lochviewer';
import { modelDeliveryIdentity } from '../../caveview/modelDelivery.ts';
import { focusForRef, legPart, stationPart, type PickedModelPart } from '../../caveview/modelParts.ts';
import {
  createSecondViewerHost,
  secondViewerFeatures,
  secondViewerMountOptions,
} from '../../caveview/secondViewerHost.ts';
import { openFullSurveyViewer, type FullSurveyViewerSource } from '../../caveview/fullSurveyViewer.ts';
import { downloadSurveyFile } from '../../caveview/surveyFileDownload.ts';
import type { SurveyViewerControls, SurveyViewerFeature, SurveyViewerHost } from '../../caveview/surveyViewerHost.ts';
import { lostToTheFile, surveyViewerOffer, type SurveyViewerPlace } from '../../caveview/surveyViewerPlaces.ts';
import { viewerFileName } from '../../caveview/viewerFileName.ts';
import { caveViewerFailure, caveViewerFailureMessage, type CaveViewerFailure } from '../../caveview/viewerLifecycle.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import { resolveDark } from '../../theme.ts';
import { useViewControl } from '../../viewlinks/useViewControl.ts';
import type { CaveViewFocusRequest } from './CaveViewPanel.tsx';
import CaveViewLabelScale from './CaveViewLabelScale.tsx';
import './CaveViewPanel.css';

/** A way for a place to open the viewer's whole interface in a window, while the viewer on screen can. */
export interface FullViewOffer {
  /**
   * Opens the window from where the reader is. Called from the reader's press, and awaits nothing.
   * False when the browser opened no window.
   */
  open(): boolean;
}

/**
 * Where a place offers the viewer's whole interface: in a window of its own, and in the place itself
 * by a switch in the corner of the model that shows its panels and toolbars over the same model and
 * takes them away again. Both are the same choice of who may see the whole interface, so both go
 * where this is given.
 */
export interface FullViewPlace {
  /** What the window shows, by the id other addresses of the survey already carry. */
  source: FullSurveyViewerSource;
  /**
   * For a place showing the 3D view alone, which draws its own button: told how to open the window
   * while the viewer on screen can, and null while it cannot. A place with the viewer's strip
   * leaves it out — the strip carries the control.
   */
  onOffer?: (offer: FullViewOffer | null) => void;
}

export interface SecondViewerPanelProps {
  model: ViewerModel;
  /** A CSS height: the viewer fills its element and draws nothing in one without a height. */
  height: string | number;
  /** Where the viewer is shown: what the place needs of it decides whether it can serve there. */
  place: SurveyViewerPlace;
  /** Which survey model this is, where the place knows: only then are links to its parts answered. */
  surveyModelId?: string;
  /** A station or a leg was clicked and can be named. Not called for a file whose names cannot be stored. */
  onPartPick?: (part: PickedModelPart) => void;
  /** Every station of the file on screen, by its stored name; an empty list while there is none. */
  onStationsLoaded?: (stations: readonly string[]) => void;
  /** An entrance marker was clicked; what the marker says. */
  onEntrancePick?: (label: string) => void;
  /** The viewer's own small strip of controls over the model, with the size of its names beside it. */
  toolbar?: boolean;
  /** A part of the model to fly to, asked for by the place; the same contract as the embedded viewer's. */
  focusRequest?: CaveViewFocusRequest;
  /** Whether a click on a station also shows the viewer's own card for it, with the file's coordinates. */
  stationCard?: boolean;
  /** Where the viewer's whole interface may be opened in a window; left out, it is never offered. */
  fullView?: FullViewPlace;
  /** Whether the station last clicked is named under the model, for a place that does nothing else with a click. */
  reportStation?: boolean;
  /** What the place does without for the file on screen, beyond what the viewer lacks; empty while there is none. */
  onLostChange?: (lost: readonly SurveyViewerFeature[]) => void;
  /**
   * The viewer, once started, turned out unable to do what this place cannot do without. The place
   * goes back to the embedded viewer; nothing else is said, because nothing failed that the reader
   * asked for.
   */
  onUnusable: () => void;
}

type Status =
  | { kind: 'loading' }
  | { kind: 'loaded'; stations: number; features: ReadonlySet<SurveyViewerFeature> }
  /** Worded when shown, so a language switch rewords it. `code` is the viewer's, when it was its. */
  | { kind: 'failed'; failure: CaveViewerFailure; code?: string };

const NOTHING_LOST: readonly SurveyViewerFeature[] = [];

// The link roster addresses a view by an id unique within the window.
let panelSequence = 0;

/**
 * The same survey in the second viewer, dankez-caveview (LochViewer), mounted in this page as a
 * library — the counterpart of the embedded viewer's panel, behind the interface every place
 * drives a viewer through.
 *
 * It brings its own React and its own three.js and draws inside a shadow root of the element
 * below, so neither this application's styles nor its own reach across. It is shown as the 3D view
 * alone, or with its small strip of controls over the model; its own ways of opening and closing a
 * file are off, because the model on screen is the one this page shows.
 *
 * <b>The viewer is handed the file's bytes, never its address.</b> A survey file is read by a
 * signed address whose token is the whole of its protection, so this panel reads it — through the
 * same shared download every viewer of the page uses — and the viewer never learns where it came
 * from.
 *
 * <b>What it offers is what the viewer reported, not what was expected of it.</b> Once started,
 * the viewer says what it can do; a viewer that cannot do what this place cannot do without is
 * taken down at once and the place told, and a file whose station names the two viewers have not
 * been shown to agree on is shown with nothing in it picked, listed or flown to.
 *
 * Taking the panel down ends the viewer and gives its drawing context back at once: a page may
 * hold only a few, and the embedded viewer and any map on the page draw from the same budget.
 */
export default function SecondViewerPanel({
  model,
  height,
  place,
  surveyModelId,
  onPartPick,
  onStationsLoaded,
  onEntrancePick,
  toolbar = false,
  focusRequest,
  stationCard = false,
  reportStation = false,
  fullView,
  onLostChange,
  onUnusable,
}: SecondViewerPanelProps) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const idRef = useRef<string>(null);
  idRef.current ??= `second-viewer-${panelSequence++}`;
  const wrapperRef = useRef<HTMLDivElement>(null);
  const mountRef = useRef<HTMLDivElement>(null);
  const hostRef = useRef<SurveyViewerHost | null>(null);
  const [status, setStatus] = useState<Status>({ kind: 'loading' });
  const [station, setStation] = useState<string | null>(null);
  /** Set when a link named a part of the survey this model turned out not to hold. */
  const [missingPart, setMissingPart] = useState(false);
  /** The element holding the viewer while it covers the screen, else null. */
  const [covering, setCovering] = useState<HTMLElement | null>(null);
  /** Whether the reader switched the viewer here to its whole interface. Every viewer starts without. */
  const [whole, setWhole] = useState(false);
  /** What the viewer on screen was last asked to show over its model, so it is asked again only for a change. */
  const controlsRef = useRef<SurveyViewerControls>('none');

  const fileName = viewerFileName(model);
  // Keyed on the file, not on its address: whatever lists the survey signs the address again every
  // few minutes, and a new signature is no reason to take the viewer down and read the file again.
  const fileIdentity = modelDeliveryIdentity(model.modelUrl);
  const modelUrlRef = useRef(model.modelUrl);
  modelUrlRef.current = model.modelUrl;

  const dark = useUiPrefsStore((state) => resolveDark(state.appearance.theme));
  const storedLabelScale = useUiPrefsStore((state) => state.modelLabelScale);
  // Read when a viewer is built, never a reason to build one: the effects below follow changes.
  const setupRef = useRef({ toolbar, language: i18n.language, dark, labelScale: storedLabelScale, stationCard });
  setupRef.current = { toolbar, language: i18n.language, dark, labelScale: storedLabelScale, stationCard };
  // The callbacks ride refs so a parent's new closure does not read the file again.
  const callbacks = useRef({ onPartPick, onStationsLoaded, onEntrancePick, onLostChange, onUnusable, fullView });
  callbacks.current = { onPartPick, onStationsLoaded, onEntrancePick, onLostChange, onUnusable, fullView };
  // Said when a browser refused the window the strip's control asked for.
  const refusedRef = useRef(() => {});
  refusedRef.current = () => void message.warning(t('caveview.viewer.fullView.blocked'));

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
    const told = callbacks.current;
    let stopped = false;
    let controller: Controller | null = null;
    let host: SurveyViewerHost | null = null;
    failedRef.current = false;
    setStatus({ kind: 'loading' });
    setStation(null);
    setMissingPart(false);
    // A new viewer is mounted with the place's own controls; the whole interface is asked for again.
    setWhole(false);
    // A claim about the file taken off the screen; the one arriving answers for itself.
    told.onStationsLoaded?.([]);
    told.onLostChange?.(NOTHING_LOST);
    const fail = (failure: CaveViewerFailure, code?: string) => {
      if (!stopped) {
        failedRef.current = true;
        setStatus({ kind: 'failed', failure, code });
      }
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
      const setup = setupRef.current;
      // The strip carries the control for the whole interface where the place offers it at all.
      const fullViewOnStrip = setup.toolbar && told.fullView !== undefined;
      controlsRef.current = setup.toolbar ? 'toolbar' : 'none';
      try {
        controller = library.mount(
          element,
          secondViewerMountOptions({
            toolbar: setup.toolbar ? { placement: 'top' } : null,
            language: setup.language,
            theme: setup.dark ? 'dark' : 'light',
            labelScale: modelLabelScale(setup.labelScale),
            stationCard: setup.stationCard,
            fullView: fullViewOnStrip,
          }),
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
      if (!surveyViewerOffer(place, host.features()).offered) {
        // What it reported is less than this place was promised: the embedded viewer serves here.
        host.destroy();
        host = null;
        controller = null;
        callbacks.current.onUnusable();
        return;
      }
      hostRef.current = host;
      // The viewer's language is the nearest of those it has to the reader's.
      host.setLanguage(setupRef.current.language);
      host.on('station', ({ station: picked }) => {
        if (picked === null) return;
        setStation(picked.name);
        callbacks.current.onPartPick?.(stationPart(picked.ref));
      });
      host.on('leg', ({ from, to }) => {
        const part = legPart(from.ref, to.ref);
        if (part !== null) callbacks.current.onPartPick?.(part);
      });
      host.on('entrance', ({ label }) => callbacks.current.onEntrancePick?.(label));
      host.on('failed', ({ failure }) => {
        callbacks.current.onStationsLoaded?.([]);
        fail(failure);
      });
      host.on('fullView', ({ resume }) => {
        // Opened at once, inside the reader's press on the strip: a browser opens a window only then.
        const source = callbacks.current.fullView?.source;
        if (source !== undefined && !openFullSurveyViewer(source, resume)) refusedRef.current();
      });
      host.on('fullscreen', ({ on }) => {
        // Asked inside the reader's press, which is the only moment a browser grants the whole
        // screen: nothing is awaited before the request. The element that covers it holds the
        // viewer and the controls this panel draws over it, which would otherwise be left behind.
        const wrapper = wrapperRef.current;
        if (on && wrapper !== null && document.fullscreenElement !== wrapper) {
          void wrapper.requestFullscreen?.().catch(() => {});
        } else if (!on && document.fullscreenElement !== null) {
          void document.exitFullscreen?.().catch(() => {});
        }
      });

      let read: ArrayBuffer;
      try {
        read = await bytes;
      } catch (error) {
        if (!stopped) fail(caveViewerFailure(error));
        return;
      }
      if (stopped) return;
      const opened = await host.open({ name: fileName, bytes: read });
      if (stopped) return;
      if (!opened.ok) {
        if (opened.failure !== null) fail(opened.failure);
        return;
      }
      const withModel = host.features();
      setStatus({ kind: 'loaded', stations: opened.model.stations, features: withModel });
      callbacks.current.onStationsLoaded?.(host.stations().map((each) => each.ref));
      callbacks.current.onLostChange?.(lostToTheFile(place, secondViewerFeatures(ready), withModel));
      if (!fullViewOnStrip && withModel.has('fullView')) {
        const shown = host;
        callbacks.current.fullView?.onOffer?.({
          open: () => {
            const source = callbacks.current.fullView?.source;
            return source !== undefined && openFullSurveyViewer(source, shown.resumeState());
          },
        });
      }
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
      told.onStationsLoaded?.([]);
      told.onLostChange?.(NOTHING_LOST);
      callbacks.current.fullView?.onOffer?.(null);
    };
  }, [fileIdentity, fileName, attempt, place]);

  const loaded = status.kind === 'loaded';
  const features = loaded ? status.features : null;

  // The reader's language and the application's light or dark, followed while the viewer is shown.
  useEffect(() => {
    hostRef.current?.setLanguage(i18n.language);
  }, [i18n.language, loaded]);
  useEffect(() => {
    hostRef.current?.setTheme(dark ? 'dark' : 'light');
  }, [dark, loaded]);
  // The size of the station names: the reader's choice, kept per browser, the same as the embedded viewer's.
  useEffect(() => {
    hostRef.current?.setLabelScale(modelLabelScale(storedLabelScale));
  }, [storedLabelScale, loaded]);

  // The whole interface in place of the place's own controls, and back: switched on the viewer as it
  // stands, so the model, the view and what the reader set there stay.
  useEffect(() => {
    const host = hostRef.current;
    if (host === null || !loaded) {
      return;
    }
    const wanted: SurveyViewerControls = whole ? 'whole' : toolbar ? 'toolbar' : 'none';
    if (controlsRef.current !== wanted) {
      controlsRef.current = wanted;
      host.setControls(wanted);
    }
  }, [whole, toolbar, loaded]);

  // The viewer watches its element itself; told at once as well, so a page that lays itself out
  // again does not show one frame drawn at the old size.
  useEffect(() => {
    const element = mountRef.current;
    if (element === null) {
      return;
    }
    const observer = new ResizeObserver(() => hostRef.current?.resize());
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  // Whether this panel's element covers the screen: the controls drawn over the model open their
  // menus inside it then, and the model fills it.
  useEffect(() => {
    const settle = () => {
      const wrapper = wrapperRef.current;
      setCovering(wrapper !== null && document.fullscreenElement === wrapper ? wrapper : null);
    };
    document.addEventListener('fullscreenchange', settle);
    return () => document.removeEventListener('fullscreenchange', settle);
  }, []);

  // ---- Links ----
  const focusOf = (ref: Parameters<typeof focusForRef>[0]) => focusForRef(ref, surveyModelId);
  useViewControl({
    id: `caveview-${idRef.current}`,
    kind: 'caveview',
    labelKey: 'viewLinks.controls.caveview',
    enabled: loaded && surveyModelId !== undefined && features?.has('focus') === true,
    canReveal: (ref) => focusOf(ref) !== null,
    reveal: (ref) => {
      const focus = focusOf(ref);
      const host = hostRef.current;
      if (focus === null || host === null) {
        return;
      }
      setMissingPart(false);
      void host.focus({ kind: focus.call, ref: focus.ref }).then((outcome) => {
        // Only the model not holding what the link named is said; a move replaced by another, or
        // cut short by the reader, passes in silence.
        if (outcome === 'missing') setMissingPart(true);
      });
    },
  });

  // ---- A part asked for by the place: once per request object, never again for a later file ----
  const performedFocusRef = useRef<CaveViewFocusRequest | undefined>(undefined);
  useEffect(() => {
    const host = hostRef.current;
    if (focusRequest === undefined || host === null || features === null || performedFocusRef.current === focusRequest) {
      return;
    }
    performedFocusRef.current = focusRequest;
    if (!features.has('focus')) {
      // This file's stations cannot be named here, which the place already says: no notice that
      // the model lacks a part it may well hold.
      focusRequest.onSettled?.(false);
      return;
    }
    let abandoned = false;
    setMissingPart(false);
    void host.focus({ kind: focusRequest.kind, ref: focusRequest.ref }).then((outcome) => {
      if (abandoned || outcome === 'abandoned') return;
      if (outcome === 'missing') setMissingPart(true);
      focusRequest.onSettled?.(outcome === 'shown');
    });
    return () => {
      abandoned = true;
    };
  }, [focusRequest, features]);

  const labelControl = toolbar && features?.has('labelScale') === true;
  const wholeSwitch = fullView !== undefined && features?.has('wholeInterface') === true;
  const wholeLabel = whole ? t('caveview.viewer.wholeInterface.hide') : t('caveview.viewer.wholeInterface.show');
  const fillsPlace = typeof height === 'string' && height.endsWith('%');

  return (
    <div
      ref={wrapperRef}
      className="second-viewer-panel"
      data-testid="second-viewer"
      data-status={status.kind}
      data-stations={loaded ? status.stations : undefined}
      data-error-code={status.kind === 'failed' ? status.code : undefined}
      // A height given as a share of the place is a share of this element, which then fills the place.
      style={{ position: 'relative', height: covering !== null || fillsPlace ? '100%' : undefined }}
    >
      {status.kind === 'loading' && (
        <Spin style={{ position: 'absolute', inset: 0, marginTop: 48, zIndex: 1 }} data-testid="second-viewer-loading" />
      )}
      {status.kind === 'failed' && (
        <Alert
          type="error"
          showIcon
          title={t('caveview.loadError')}
          description={caveViewerFailureMessage(status.failure, t)}
          action={
            <Button size="small" onClick={() => setAttempt((count) => count + 1)} data-testid="second-viewer-retry">
              {t('caveview.tryAgain')}
            </Button>
          }
          data-testid="second-viewer-error"
        />
      )}
      {/* In the corner of the model the viewer leaves empty with its strip and with its whole
          interface alike. The size of names sits beside the viewer's own strip, which is where the
          names it sizes are turned on; its menu opens inside the element covering the screen while
          it does, where nothing outside is drawn. */}
      {(labelControl || wholeSwitch) && (
        <div className="second-viewer-corner" data-testid="second-viewer-corner">
          {wholeSwitch && (
            <Tooltip title={wholeLabel} placement="topLeft" getPopupContainer={covering !== null ? () => covering : undefined}>
              <Button
                className="second-viewer-whole-switch"
                size="small"
                icon={whole ? <ShrinkOutlined /> : <AppstoreOutlined />}
                aria-label={wholeLabel}
                aria-pressed={whole}
                data-testid="second-viewer-whole-interface"
                onClick={() => setWhole((shown) => !shown)}
              >
                {whole ? t('caveview.viewer.wholeInterface.hideShort') : t('caveview.viewer.wholeInterface.showShort')}
              </Button>
            </Tooltip>
          )}
          {labelControl && <CaveViewLabelScale popupContainer={covering ?? undefined} />}
        </div>
      )}
      {missingPart && (
        <Alert
          className="caveview-panel-notice"
          type="warning"
          showIcon
          closable
          onClose={() => setMissingPart(false)}
          title={t('caveview.notInThisModel')}
          data-testid="caveview-missing-part"
        />
      )}
      <div
        ref={mountRef}
        data-testid="second-viewer-library"
        role="region"
        aria-label={t('caveview.viewer.names.lochviewer')}
        style={{
          width: '100%',
          height: covering !== null ? '100%' : height,
          position: 'relative',
          display: status.kind === 'failed' ? 'none' : undefined,
        }}
      />
      {reportStation && (
        <Typography.Text type="secondary" data-testid="second-viewer-status">
          {status.kind === 'loading'
            ? t('caveview.viewer.sending')
            : status.kind === 'loaded'
              ? station === null
                ? t('caveview.viewer.loaded', { count: status.stations })
                : t('caveview.viewer.station', { name: station })
              : null}
        </Typography.Text>
      )}
    </div>
  );
}
