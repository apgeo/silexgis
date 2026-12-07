// SPDX-License-Identifier: AGPL-3.0-or-later
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { CloseOutlined, LayoutOutlined } from '@ant-design/icons';
import { Alert, Popover, Result, Typography } from 'antd';
import Button from '../Button.tsx';
import Scene3DLoading from './Scene3DLoading.tsx';
import { importWithRetry, isCodeDownloadFailure } from '../../codeLoading.ts';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import {
  type MapLayerInfo,
  useFeatureTypes,
  useMapConfig,
  useMapLayers,
} from '../../api/hooks.ts';
import { useGeofileLayers, useRasterMapLayers } from '../../api/hooks/mapLayers.ts';
import { isSettledRefusal } from '../../api/client.ts';
import { layerReadsFailed } from '../map/layerReads.ts';
import {
  onFeatureTypeCatalogChanged,
  setFeatureTypeCatalog,
} from '../../map/featureTypeCatalog.ts';
import { onEntranceSymbolsChanged, setEntranceSymbols } from '../../map/entranceSymbols.ts';
import { onMapFilterChange, onMapFilterRefusal } from '../../map/mapFilters.ts';
import { ANCHORED_TO_SURFACE, type Altitude3DPlacement } from '../../scene3d/altitude3d.ts';
import {
  isDrawableIn3d,
  syncBaseImagery,
  syncTileOverlayImagery,
  type CatalogueImageryContext,
} from '../../scene3d/baseImagery3d.ts';
import type { RenderedSourceStatus } from '../../scene3d/renderedTiles3d.ts';
import { syncRasterImagery } from '../../scene3d/rasterOverlay3d.ts';
import {
  applyCamera3D,
  readCamera3D,
  toSceneCamera,
  type Camera3DState,
} from '../../scene3d/camera3d.ts';
import {
  attachCaveData3d,
  limitsFromMapConfig,
  EMPTY_CAVE_DATA_3D_STATE,
  type CaveData3DHandle,
  type CaveData3DState,
} from '../../scene3d/caveData3d.ts';
import { attachFilterLayers3d, type FilterLayers3DHandle } from '../../scene3d/filterLayers3d.ts';
import {
  attachClosestApproach3d,
  type ClosestApproach3DHandle,
} from '../../scene3d/closestApproach3d.ts';
import {
  attachOverburdenHighlight3d,
  type OverburdenHighlight3DHandle,
} from '../../scene3d/overburdenHighlight3d.ts';
import { geoJsonBounds } from '../../scene3d/geoJson3d.ts';
import {
  attachGeofileTracks3d,
  EMPTY_GEOFILE_TRACKS_3D_STATE,
  type GeofileTracks3DHandle,
  type GeofileTracks3DState,
} from '../../scene3d/geofileTracks3d.ts';
import type { OverlayRect } from '../../scene3d/overlayPlacement.ts';
import { takePendingReveal3d } from '../../scene3d/pendingReveal3d.ts';
import { imageWithCredits, sceneImageFileName } from '../../scene3d/sceneImage3d.ts';
import { activePreset, presetCamera, type Camera3DPreset } from '../../scene3d/presets3d.ts';
import { claimSceneSurface, sceneSurfaceElement } from '../../scene3d/sceneSurface.ts';
import {
  pickMatchesSelection,
  pickPayload,
  samePickTarget,
  selectionFromPick,
  type Scene3DPickPayload,
} from '../../scene3d/selection3d.ts';
import type {
  Scene3DAnchor,
  Scene3DCore,
  Scene3DProjection,
  Scene3DScreenPosition,
  Scene3DSurfaceState,
} from '../../scene3d/scene3dEngine.ts';
import {
  boundsCentre,
  finerBuildAt,
  terrainCandidates,
  type TerrainBuildChoice,
  type TerrainCandidate3D,
} from '../../scene3d/terrainBuilds3d.ts';
import {
  checkTerrainSource,
  type TerrainSourceProblem,
} from '../../scene3d/terrainSource3d.ts';
import type { Scene3DSession } from '../../scene3d/scene3dContext.ts';
import {
  attachSurveyMesh3d,
  DEFAULT_MESH_ASK_ABOVE_BYTES,
  EMPTY_SURVEY_MESH_3D_STATE,
  SURVEY_MESH_LAYER_ID,
  type SurveyMesh3DHandle,
  type SurveyMesh3DState,
} from '../../scene3d/surveyMesh3d.ts';
import {
  attachSurveyMeshesInView3d,
  EMPTY_SURVEY_MESHES_IN_VIEW_3D_STATE,
  meshesInViewLimitsInForce,
  type SurveyMeshesInView3DHandle,
  type SurveyMeshesInView3DState,
} from '../../scene3d/surveyMeshesInView3d.ts';
import { attachScene3dHash } from '../../scene3d/urlHash3d.ts';
import { attachViewSync3d, type ViewSync3dHandle } from '../../scene3d/viewSync3d.ts';
import { supportsWebGl2 } from '../../scene3d/webglSupport.ts';
import { saveBlob } from '../../api/download.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import { coarsePointer } from '../../map/pointer.ts';
import { pointCloudDetailInForce } from '../../scene3d/pointCloudDetail.ts';
import {
  attachScansInView3d,
  EMPTY_SCANS_IN_VIEW_3D_STATE,
  SCANS_IN_VIEW_LAYER_ID,
  scansInViewLimitsInForce,
  type ScansInView3DHandle,
  type ScansInView3DState,
} from '../../scene3d/scansInView3d.ts';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';
import { exaggerationInForce, formatExaggeration, readExaggeration } from '../../scene3d/exaggeration3d.ts';
import { onSurfaceFeaturesChanged } from '../../workspace/surfaceFeatureRefresh.ts';
import { setActiveViewCamera } from '../../workspace/viewCamera.ts';
import { APPROXIMATE_SPAN_DEGREES, isGeographic } from '../../viewlinks/geoTargets.ts';
import { followReveal } from '../../viewlinks/reveal.ts';
import type { ResourceRef } from '../../viewlinks/resourceRef.ts';
import { useViewControl } from '../../viewlinks/useViewControl.ts';
import Scene3DCameraControls from './Scene3DCameraControls.tsx';
import Scene3DFlyby from './flyby/Scene3DFlyby.tsx';
import type { FlybyScene } from './flyby/useFlyby.ts';
import {
  createScene3DLookTarget,
  drawBackground,
  drawCaveDataLayers,
  drawFeatureLayers,
  drawFilterLayers,
  drawHeldImagery,
  drawTracks,
  emptyLookHeld,
  switchedOn,
  type Scene3DLookSettings,
} from './scene3dFlybyLook.ts';
import Scene3DLayerPanel from './Scene3DLayerPanel.tsx';
import Scene3DOverlay from './Scene3DOverlay.tsx';
import {
  meshesInViewMessage,
  meshesInViewNeedsNotice,
  scansInViewMessage,
  scansInViewNeedsNotice,
  meshProgressMessage,
} from './meshMessages.ts';
import { formatSize } from '../attachments/fileFormat.ts';
import Lightbox from '../gallery/Lightbox.tsx';
import {
  attachStationPhotos3d,
  EMPTY_STATION_PHOTOS_3D_STATE,
  isStationPhotosPickId,
  STATION_PHOTOS_SOURCE_ID,
  type StationPhotos3DHandle,
  type StationPhotos3DPlace,
  type StationPhotos3DState,
} from '../../scene3d/stationPhotos3d.ts';
import { cutawayPauseMessage, terrainProblemMessage } from './surfaceMessages.ts';
import { dismissedSceneNotices } from '../../stores/sceneNoticesStore.ts';
import { watchCreditsHeight } from './creditsClearance.ts';
import './Scene3DView.css';

/** Whether two reports say the same, so a source repeating itself does not re-render the view. */
function sameImageryStatus(known: RenderedSourceStatus | undefined, next: RenderedSourceStatus): boolean {
  if (!known || known.state !== next.state) {
    return false;
  }
  return known.state === 'ready' || (next.state !== 'ready' && known.code === next.code);
}

/** The settings a flyby falls back on before the view has rendered once. */
const NO_LOOK_SETTINGS: Scene3DLookSettings = {
  catalog: [],
  activeBaseId: undefined,
  baseOpacity: {},
  overlayVisible: {},
  overlayOpacity: {},
  visibleTileOverlayIds: [],
  tileOverlayOpacity: {},
  rasters: [],
  visibleRasterIds: [],
  rasterOpacity: {},
  geofiles: [],
  visibleGeofileIds: [],
  filterLayers: [],
  unreadableFilterLayers: [],
  surfaceMode: 'overlay',
  wallsMode: 'selected',
  exaggeration: 1,
};
const NO_CATALOG: MapLayerInfo[] = [];

/** One empty list for every render in which the configuration has not arrived or has no builds. */
const NO_TERRAIN_BUILDS: TerrainBuildChoice[] = [];

/** How long the camera has to be still before finer ground is offered — the data loaders' own settle. */
export const TERRAIN_OFFER_SETTLE_MILLISECONDS = 250;

export interface Scene3DViewProps {
  /** CSS height of the scene surface. */
  height?: number | string;
  /**
   * Whether this mount owns the browser's URL hash.
   *
   * There is one hash per window and the flat map already writes to it, so only a view that fills
   * the window claims it — the 3D route does, a 3D panel sitting beside the map does not. Two
   * writers would overwrite each other on every camera move and the last one to settle would win,
   * which is not a shareable position at all.
   */
  syncUrlHash?: boolean;
}

/**
 * React shell around the 3D scene: it owns the element the scene draws into and the states the
 * user can see (starting, running, unsupported, failed), and nothing else. The scene itself lives
 * outside React in its own module — a drawing surface with GPU resources behind it cannot be
 * rebuilt every render — so this component never holds engine objects in state; it holds a handle
 * and asks React to re-run the effects that talk to it.
 */
export default function Scene3DView({ height = '100%', syncUrlHash = false }: Scene3DViewProps) {
  const { t, i18n } = useTranslation();
  const dismissedNotices = dismissedSceneNotices((state) => state.dismissed);
  const dismissNotice = dismissedSceneNotices((state) => state.dismiss);
  const slotRef = useRef<HTMLDivElement>(null);
  const wrapRef = useRef<HTMLDivElement>(null);

  // The notices over the bottom of the scene stand above the engine's attribution strip by its
  // measured height, which changes with the scene's width and with what is drawn.
  useEffect(() => {
    const slot = slotRef.current;
    const wrap = wrapRef.current;
    return slot && wrap ? watchCreditsHeight(slot, wrap) : undefined;
  }, []);

  // Answered once, before anything is downloaded: the engine chunk is a megabyte that a browser
  // which cannot draw the scene should never be asked to fetch.
  const [webGl2] = useState(supportsWebGl2);

  const [status, setStatus] = useState<'loading' | 'ready' | 'error' | 'contextLost'>('loading');
  const [errorDetail, setErrorDetail] = useState<string>();
  // The engine's code did not arrive (a slow or dropped connection, or an installation updated
  // since the page was opened) — told apart because it is not a fault of the view and asks for a
  // different answer from the person: try again, or reload.
  const [downloadFailed, setDownloadFailed] = useState(false);
  // Incremented to build the scene again after the browser has taken its graphics context away.
  // It is a dependency of the effect that owns the scene, so changing it is the rebuild.
  const [rebuildToken, setRebuildToken] = useState(0);
  // Where the camera was when the context was lost, put back on the scene built to replace it. A
  // page that owns the address would find it there, but a docked or panel view has nothing else
  // that remembers, and would reopen over the default place in perspective.
  const cameraBeforeLossRef = useRef<Camera3DState | null>(null);
  // False while another mount in this window is showing the one scene there is.
  const [showingHere, setShowingHere] = useState(true);

  // The scene arrives asynchronously and is not React state; the counter is what tells the
  // effects below that the handle in the ref has changed.
  const engineRef = useRef<Scene3DCore | null>(null);
  const [engineVersion, setEngineVersion] = useState(0);
  // Where the pointer rests over the scene; see `createHoverPointer`.
  const [hoverPointer] = useState(createHoverPointer);
  const queryClient = useQueryClient();

  /**
   * Frames whatever a reference names, once its position has been read.
   *
   * One function for the two ways a reveal arrives: sent to the view control below by a hyperlink
   * while the scene is open, or parked before the scene existed by a page that opened it. Both
   * must put the camera in the same place, so there is one way of putting it there.
   */
  const [revealProblem, setRevealProblem] = useState<string | undefined>(undefined);
  const frameReveal = useCallback(
    (ref: ResourceRef) => {
      setRevealProblem(undefined);
      followReveal(queryClient, ref, (target) => {
        const engine = engineRef.current;
        const bounds = target === null ? undefined : geoJsonBounds(target.geometry);
        if (engine !== null && bounds) {
          // A snapped point's box is a single position, so the camera would drop to the same
          // height it uses for a surveyed station over a spot that can be kilometres out. Widening
          // to about the grid it was snapped to is what makes the picture say how well the place
          // is actually known.
          const [west, south, east, north] = bounds;
          const pad = target?.approximate ? APPROXIMATE_SPAN_DEGREES / 2 : 0;
          engine.fitBounds([west - pad, south - pad, east + pad, north + pad], { animate: true });
        }
      }, setRevealProblem);
    },
    [queryClient],
  );

  // Somewhere a hyperlink in a text panel can be sent, for as long as there is a scene to send
  // it to. Off while another mount in this window holds the one scene, and off before the scene
  // has arrived: a control that accepted a reveal it could not draw would look, to the reader,
  // exactly like a link that does not work.
  useViewControl({
    id: 'scene3d',
    kind: 'scene3d',
    labelKey: 'viewLinks.controls.scene3d',
    enabled: showingHere && engineVersion > 0,
    canReveal: isGeographic,
    reveal: frameReveal,
  });

  // A page that opened this scene on a cave could not send the reveal the way a hyperlink does —
  // there was no scene to send to — so it parked the request, and the scene takes it the moment
  // its engine is up. Taking it empties the slot, so a scene rebuilt after a lost context, or
  // mounted again minutes later, does not fly back to a cave the viewer has since left. The
  // selection was set by the same page, so the walls load on their own.
  useEffect(() => {
    if (!engineRef.current || !showingHere) {
      return;
    }
    const pending = takePendingReveal3d();
    if (pending) {
      frameReveal(pending);
    }
  }, [engineVersion, showingHere, frameReveal]);

  useEffect(() => {
    if (!webGl2) {
      return;
    }
    let disposed = false;
    let session: Scene3DSession | null = null;
    let unsubscribeRenderError: (() => void) | undefined;
    let unsubscribeContextLoss: (() => void) | undefined;
    setStatus('loading');
    setErrorDetail(undefined);
    setDownloadFailed(false);

    // The scene is built inside the window's one drawing surface, which this borrows for as long
    // as it is mounted. Borrowing rather than supplying an element is what makes a second view of
    // the scene join this one instead of asking for a second graphics context: whoever builds the
    // scene is always handed the same element, so there is never a second one to build it in.
    const releaseSurface = slotRef.current
      ? claimSceneSurface(slotRef.current, setShowingHere)
      : undefined;

    (async () => {
      // Imported here rather than at the top of the file so the engine and its runtime assets
      // are fetched by the sessions that open a 3D view and by no others. It is the largest download
      // of the application, so it is the one a slow connection is likeliest to drop: asked for again
      // before anybody is told.
      const { acquireScene3D } = await importWithRetry(() => import('../../scene3d/scene3dContext.ts'));
      if (disposed) {
        return;
      }
      session = acquireScene3D(sceneSurfaceElement());
      unsubscribeRenderError = session.engine.subscribeRenderError((message) => {
        if (!disposed) {
          setStatus('error');
          setErrorDetail(message);
        }
      });
      // The browser can take the graphics context away for reasons that have nothing to do with
      // this application — a phone backgrounded and returned to, a driver reset, memory pressure.
      // The GPU resources do not survive it, so the first answer is to build the scene again;
      // bumping the token re-runs this whole effect, which is exactly that. Where the camera was
      // looking is held as plain degrees and metres outside the scene, so the rebuilt one opens
      // where the old one was and a viewer sees a flicker rather than a loss.
      unsubscribeContextLoss = session.engine.subscribeContextLoss((state) => {
        if (disposed) {
          return;
        }
        if (state === 'recovering') {
          if (session) {
            cameraBeforeLossRef.current = readCamera3D(session.engine);
          }
          setRebuildToken((token) => token + 1);
        } else {
          setStatus('contextLost');
        }
      });
      const restored = cameraBeforeLossRef.current;
      cameraBeforeLossRef.current = null;
      if (restored) {
        applyCamera3D(session.engine, restored);
      }
      engineRef.current = session.engine;
      setEngineVersion((version) => version + 1);
      setStatus('ready');
      // Arms the next recovery — after a rebuild only. Without it a scene that came back cleanly
      // would refuse to come back from a later, unrelated loss: the guard that stops a rebuild
      // loop cannot tell a repeat from a new fault until one rebuild has been seen to work. Not
      // on the first build, which recovered from nothing: armed there, a loss in the first
      // seconds after opening would count as a repeat and stop the view instead of rebuilding it.
      if (rebuildToken > 0) {
        session.engine.reportContextRecovered();
      }
    })().catch((error: unknown) => {
      if (disposed) {
        return;
      }
      setStatus('error');
      setDownloadFailed(isCodeDownloadFailure(error));
      setErrorDetail(error instanceof Error ? error.message : String(error));
    });

    return () => {
      disposed = true;
      unsubscribeRenderError?.();
      unsubscribeContextLoss?.();
      engineRef.current = null;
      session?.release();
      session = null;
      releaseSurface?.();
    };
  }, [webGl2, rebuildToken]);

  const layersRead = useMapLayers();
  const layers = layersRead.data;
  const [activeBaseId, setActiveBaseId] = useState<number>();

  // What a flyby holds of the look while it plays, and the viewer's own settings it falls back on.
  // Both live outside React state: a flyby changes the look on every frame, and the view's effects
  // read them at the moment they draw so a setting changed elsewhere meanwhile never undoes the
  // flyby's, and the flyby's never reaches the shared settings.
  const lookHeldRef = useRef(emptyLookHeld());
  const lookSettingsRef = useRef<Scene3DLookSettings>(NO_LOOK_SETTINGS);

  // How each catalogue layer the scene draws itself stands — a GeoTIFF it cannot read, a vector
  // entry drawn by its stand-in — keyed by catalogue id, for the layer list to say beside the entry.
  const [imageryStatus, setImageryStatus] = useState<Record<number, RenderedSourceStatus>>({});
  const reportImagery = useCallback((catalogId: number, status: RenderedSourceStatus) => {
    setImageryStatus((previous) =>
      sameImageryStatus(previous[catalogId], status) ? previous : { ...previous, [catalogId]: status },
    );
  }, []);
  // A vector style's labels are drawn into its tiles in the language the layer was created in: a
  // layer already in the scene keeps its tiles through a language switch, and takes the new
  // language the next time the scene is built.
  const language = i18n.resolvedLanguage ?? i18n.language;
  const imageryContext = useMemo<CatalogueImageryContext | undefined>(
    () => (layers ? { catalog: layers, language, report: reportImagery } : undefined),
    [layers, language, reportImagery],
  );

  // What each kind of surface feature is called, which is how a feature drawn here gets named in
  // a tooltip. The flat map fills the same catalog when it opens; this view has to fill it as
  // well, because a session that goes straight to the 3D route never opens the flat map and would
  // otherwise show every feature as unnamed.
  const { data: featureTypes } = useFeatureTypes();
  useEffect(() => {
    if (featureTypes) {
      setFeatureTypeCatalog(featureTypes);
    }
  }, [featureTypes]);

  useEffect(() => {
    if (!layers) {
      return;
    }
    // The basemap the scene opens on, and the one it falls back to when the chosen one turns out
    // not to draw (a GeoTIFF whose header cannot be read): the installation's default, else the
    // first it lists, among those the scene can drape and has not found unusable. Falling back
    // rather than keeping the choice, because the alternative is an empty globe; the list still
    // shows the unusable entry, with the reason.
    const usable = layers.filter(
      (l) => l.isBase && isDrawableIn3d(l, layers) && imageryStatus[Number(l.id)]?.state !== 'unavailable',
    );
    const current = activeBaseId === undefined ? undefined : usable.find((l) => Number(l.id) === activeBaseId);
    if (!current) {
      const next = usable.find((l) => l.isDefault) ?? usable[0];
      if (next && Number(next.id) !== activeBaseId) {
        setActiveBaseId(Number(next.id));
      }
    }
  }, [layers, activeBaseId, imageryStatus]);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine || !imageryContext || activeBaseId === undefined) {
      return;
    }
    syncBaseImagery(engine, imageryContext, activeBaseId);
    // A flyby showing another background keeps showing it; with none playing this is the choice above.
    drawBackground(engine, lookSettingsRef.current, lookHeldRef.current);
    // Nothing moved the camera, and the scene only draws when asked to.
    engine.requestRender();
  }, [imageryContext, activeBaseId, engineVersion]);

  // ---- catalogue overlays and this installation's own georeferenced maps ----

  const scene3dCoupledToMap = useWorkspaceStore((s) => s.scene3dCoupledToMap);
  const setScene3dCoupledToMap = useWorkspaceStore((s) => s.setScene3dCoupledToMap);
  const visibleTileOverlayIds = useWorkspaceStore((s) => s.visibleTileOverlayIds);
  const setTileOverlayVisible = useWorkspaceStore((s) => s.setTileOverlayVisible);
  const tileOverlayOpacity = useWorkspaceStore((s) => s.tileOverlayOpacity);
  const setTileOverlayOpacity = useWorkspaceStore((s) => s.setTileOverlayOpacity);
  const visibleRasterIds = useWorkspaceStore((s) => s.visibleRasterIds);
  const setRasterVisible = useWorkspaceStore((s) => s.setRasterVisible);
  const rasterOpacity = useWorkspaceStore((s) => s.rasterOpacity);
  // The same list the flat map offers — every map ready to draw — so the two views agree.
  const rastersRead = useRasterMapLayers();
  const rasterLayers = rastersRead.data;
  const rasters = useMemo(() => rasterLayers ?? [], [rasterLayers]);

  // The installation's imported files, and the flat map's own choice of which are on: a viewer
  // moving between the views finds the same tracks drawn in both, rather than two selections of
  // one thing. It reads the flat map's own list, so the two offer the same files.
  const visibleGeofileIds = useWorkspaceStore((s) => s.visibleGeofileIds);
  const setGeofileVisible = useWorkspaceStore((s) => s.setGeofileVisible);
  const geofilesRead = useGeofileLayers();
  const geofileLayers = geofilesRead.data;
  // Without the catalogue the globe has no ground picture at all, and without the file and picture
  // lists the overlays switched on are missing; a bare globe must not be the only sign of either.
  const layerReads = layerReadsFailed([layersRead, rastersRead, geofilesRead]);
  const geofiles = useMemo(() => geofileLayers ?? [], [geofileLayers]);

  // After the basemap effect above and never before it, because a globe composites its imagery in
  // the order the layers were added: an overlay created first would be drawn under an opaque
  // picture of the ground, which nothing reports and nothing on screen explains.
  useEffect(() => {
    const engine = engineRef.current;
    if (!engine || !imageryContext) {
      return;
    }
    syncTileOverlayImagery(engine, imageryContext, new Set(visibleTileOverlayIds), tileOverlayOpacity);
    drawHeldImagery(engine, lookSettingsRef.current, lookHeldRef.current);
    engine.requestRender();
  }, [imageryContext, visibleTileOverlayIds, tileOverlayOpacity, engineVersion, activeBaseId]);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine) {
      return;
    }
    // Flattening a raster takes seconds and touches a second drawing context, so this is the one
    // imagery effect that is asynchronous. Nothing is awaited by the caller: the scene is usable
    // throughout and each sheet appears when it is ready.
    void syncRasterImagery(engine, rasters, new Set(visibleRasterIds), rasterOpacity).then(() => {
      const now = engineRef.current;
      if (now) {
        drawHeldImagery(now, lookSettingsRef.current, lookHeldRef.current);
        now.requestRender();
      }
    });
  }, [rasters, visibleRasterIds, rasterOpacity, engineVersion]);

  // ---- what a viewer can turn off, fade and cut into ----

  const baseOpacity = useWorkspaceStore((s) => s.baseOpacity);
  const setBaseOpacity = useWorkspaceStore((s) => s.setBaseOpacity);
  const overlayVisible = useWorkspaceStore((s) => s.overlayVisible);
  const setOverlayVisible = useWorkspaceStore((s) => s.setOverlayVisible);
  const overlayOpacity = useWorkspaceStore((s) => s.overlayOpacity);
  const setOverlayOpacity = useWorkspaceStore((s) => s.setOverlayOpacity);
  // The layers drawn from saved filters, the same list the flat map draws, switched and faded with it.
  const filterLayers = useWorkspaceStore((s) => s.filterLayers);
  const unreadableFilterLayers = useWorkspaceStore((s) => s.unreadableFilterLayers);
  const surfaceMode = useWorkspaceStore((s) => s.scene3dSurfaceMode);
  const setSurfaceMode = useWorkspaceStore((s) => s.setScene3dSurfaceMode);
  const [surfaceState, setSurfaceState] = useState<Scene3DSurfaceState>();

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine || !layers) {
      return;
    }
    // Every base keeps its own value and only one of them is visible at a time, so this is
    // applied to all of them rather than to the active one: switching basemap then shows that
    // layer at the transparency it was left at.
    drawBackground(engine, lookSettingsRef.current, lookHeldRef.current);
    engine.requestRender();
  }, [layers, baseOpacity, activeBaseId, engineVersion]);

  // ---- cave data, picking and selection ----

  const dataRef = useRef<CaveData3DHandle | null>(null);
  const filterLayersRef = useRef<FilterLayers3DHandle | null>(null);
  /** The layers of features a flyby draws itself: a loader of their own, so the viewer's list never holds them. */
  const flybyFeatureLayersRef = useRef<FilterLayers3DHandle | null>(null);
  // Where two caves come closest, if a pair has been measured. Held apart from the loader above
  // for the same reason the walls are: nothing about it is camera-driven — it is drawn because
  // somebody asked a question on a cave's page, and it stays until they ask a different one.
  const approachRef = useRef<ClosestApproach3DHandle | null>(null);
  // The place on a passage a reading from the overburden curve came from. Held apart for the same
  // reason: it is drawn because somebody pressed a point on a chart on a cave's page, and it stays
  // until they press a different one.
  const overburdenRef = useRef<OverburdenHighlight3DHandle | null>(null);
  const [dataState, setDataState] = useState<CaveData3DState>(EMPTY_CAVE_DATA_3D_STATE);
  // Whether a load of the cave data has started and finished since the view opened. "Not loading"
  // alone is also true in the moment before the first load starts, which is what a reader from
  // outside — a browser test waiting for the view to fill in — would otherwise take for done.
  const [dataLoadedOnce, setDataLoadedOnce] = useState(false);
  const sawDataLoadingRef = useRef(false);
  useEffect(() => {
    if (dataState.loading) {
      sawDataLoadingRef.current = true;
    } else if (sawDataLoadingRef.current) {
      setDataLoadedOnce(true);
    }
  }, [dataState.loading]);
  const [caveFramable, setCaveFramable] = useState(false);

  // The walls of one cave, held apart from the camera-driven loader above because nothing about
  // them is camera-driven: they are read because a viewer picked a cave, and released again the
  // moment the pick moves on.
  const meshRef = useRef<SurveyMesh3DHandle | null>(null);
  /** The photographs of the selected cave, placed at the stations they are linked to. */
  const photosRef = useRef<StationPhotos3DHandle | null>(null);
  const [photosState, setPhotosState] = useState<StationPhotos3DState>(EMPTY_STATION_PHOTOS_3D_STATE);
  /** The photographs of the place whose marker was pressed, open in the picture viewer. */
  const [openPhotos, setOpenPhotos] = useState<{ place: StationPhotos3DPlace; index: number } | null>(null);
  const [meshState, setMeshState] = useState<SurveyMesh3DState>(EMPTY_SURVEY_MESH_3D_STATE);

  // The walls of every cave in view, which is the other way of asking for walls and the only
  // camera-driven one. A loader of its own because it answers to a budget the selected cave's
  // walls do not have, and because only one of the two ever holds anything at a time.
  const meshesInViewRef = useRef<SurveyMeshesInView3DHandle | null>(null);
  const scansInViewRef = useRef<ScansInView3DHandle | null>(null);
  const [scansInViewState, setScansInViewState] = useState<ScansInView3DState>(EMPTY_SCANS_IN_VIEW_3D_STATE);
  const [meshesInViewState, setMeshesInViewState] = useState<SurveyMeshesInView3DState>(
    EMPTY_SURVEY_MESHES_IN_VIEW_3D_STATE,
  );

  // Lines from imported files: camera-driven like the cave data, but chosen file by file, and
  // nothing else in the scene is derived from them — so a loader of their own.
  const tracksRef = useRef<GeofileTracks3DHandle | null>(null);
  const [tracksState, setTracksState] = useState<GeofileTracks3DState>(
    EMPTY_GEOFILE_TRACKS_3D_STATE,
  );
  // Whether the viewer's saved-filter layers, or a flyby's own, failed to load: each loader keeps
  // what it drew, so a failure is otherwise a layer that looks like it matches nothing here.
  const [filterLayersFailed, setFilterLayersFailed] = useState({ listed: false, flyby: false });

  // The view exchange, held in a ref for the same reason as the handles above: the effect that
  // owns it must not re-run when coupling is switched, so the switch reaches it from outside.
  const syncRef = useRef<ViewSync3dHandle | null>(null);

  // What the camera is doing, read back from the scene so the preset buttons describe the camera
  // rather than the last button pressed. Undefined until the scene exists.
  const [camera, setCamera] = useState<Camera3DState>();

  // ---- flybys ----

  /** Whether the flyby tool is open over the scene. */
  const [flybyOpen, setFlybyOpen] = useState(false);
  const flybyCloseRequest = useRef<(() => void) | null>(null);
  // Whether a flyby has the camera. Held twice: as state for the chrome that is held meanwhile, and
  // in a ref for the exchange with the flat map and the address bar, which ask at the moment of
  // each message and must not make the effect that owns them run again.
  const [flybyActive, setFlybyActive] = useState(false);
  const flybyActiveRef = useRef(false);
  const changeFlybyActive = useCallback((active: boolean) => {
    flybyActiveRef.current = active;
    setFlybyActive(active);
  }, []);
  // Where surveyed altitudes are drawn, as last applied to the scene: for whoever has to say, at a
  // moment of its own choosing, where the scene has its caves.
  const placementRef = useRef<Altitude3DPlacement>(ANCHORED_TO_SURFACE);
  // Everything the tool asks of this view, read through the refs at the moment it is asked, so the
  // object never changes and a scene rebuilt under a flyby is simply the scene it finds next.
  const flybyScene = useMemo<FlybyScene>(
    () => ({
      engine: () => engineRef.current,
      cavesInView: () => dataRef.current?.cavesInView() ?? [],
      caveLines: (caveId) => dataRef.current?.caveLines(caveId) ?? [],
      // The loaders reload when the camera comes to rest, and a camera in flight never does.
      refreshData: () => {
        dataRef.current?.reload();
        filterLayersRef.current?.reload();
        flybyFeatureLayersRef.current?.reload();
        tracksRef.current?.reload();
        meshesInViewRef.current?.reload();
        scansInViewRef.current?.reload();
      },
      dataLoading: () => {
        const mesh = meshRef.current?.getState().status;
        const meshes = meshesInViewRef.current?.getState();
        const scans = scansInViewRef.current?.getState();
        return Boolean(
          dataRef.current?.getState().loading ||
            tracksRef.current?.getState().loading ||
            mesh === 'looking' ||
            mesh === 'loading' ||
            meshes?.listing ||
            (meshes?.loading ?? 0) > 0 ||
            scans?.listing ||
            (scans?.loading ?? 0) > 0,
        );
      },
      wrap: () => wrapRef.current,
      surface: () => slotRef.current,
      // Of the two ways walls are drawn, only the selected cave's waits for a yes: the walls of
      // every cave in view are held to a budget instead, and never ask.
      walls: {
        pending: (caveIds) => {
          const mesh = meshRef.current?.getState();
          return mesh?.status === 'asking' &&
            mesh.caveId !== undefined &&
            mesh.meshSizeBytes !== undefined &&
            caveIds.includes(mesh.caveId)
            ? [{ caveId: mesh.caveId, bytes: mesh.meshSizeBytes }]
            : [];
        },
        agree: (caveIds) => {
          const mesh = meshRef.current;
          const asking = mesh?.getState();
          if (mesh && asking?.status === 'asking' && asking.caveId !== undefined && caveIds.includes(asking.caveId)) {
            mesh.confirmDownload();
          }
        },
      },
      relief: () => lookSettingsRef.current.exaggeration,
      altitudePlacement: () => placementRef.current,
      caveSurveyTop: (caveId) => dataRef.current?.caveSurveyTop(caveId),
      look: createScene3DLookTarget(
        {
          engine: () => engineRef.current,
          data: () => dataRef.current,
          filterLayers: () => filterLayersRef.current,
          featureLayers: () => flybyFeatureLayersRef.current,
          tracks: () => tracksRef.current,
          mesh: () => meshRef.current,
          meshesInView: () => meshesInViewRef.current,
          scans: () => scansInViewRef.current,
          photos: () => photosRef.current,
          settings: () => lookSettingsRef.current,
        },
        lookHeldRef.current,
      ),
    }),
    [],
  );

  useEffect(() => {
    const engine = engineRef.current;
    // Only the mount actually showing the scene drives it. Two mounts share one scene, and if both
    // loaded data into it they would build two batches under each source id and take each other's
    // out of the scene; two of them registering as "the view on screen" would likewise leave the
    // detail panel's buttons moving a scene nobody is looking at. The displaced mount is inert
    // until it gets the surface back.
    if (!engine || !showingHere) {
      return;
    }
    // The element the scene draws into, captured now: it is the one this subscription belongs to,
    // and the cleanup has to reset the cursor on that element rather than on whatever is current
    // by the time it runs.
    const surface = sceneSurfaceElement();
    const data = attachCaveData3d(engine);
    dataRef.current = data;
    const filterLayers3d = attachFilterLayers3d(engine);
    filterLayersRef.current = filterLayers3d;
    const flybyFeatureLayers3d = attachFilterLayers3d(engine);
    flybyFeatureLayersRef.current = flybyFeatureLayers3d;
    const unsubscribeFilterLayers = filterLayers3d.subscribe(({ loadFailed }) =>
      setFilterLayersFailed((held) => ({ ...held, listed: loadFailed })),
    );
    const unsubscribeFlybyFeatureLayers = flybyFeatureLayers3d.subscribe(({ loadFailed }) =>
      setFilterLayersFailed((held) => ({ ...held, flyby: loadFailed })),
    );
    const mesh = attachSurveyMesh3d(engine);
    meshRef.current = mesh;
    // Each cave's top is read through the loader at the moment its walls are placed, for the
    // reason the measured line below reads them that way: one cave, one top, for everything drawn
    // of it.
    const meshesInView = attachSurveyMeshesInView3d(engine, (caveId) => data.caveSurveyTop(caveId));
    meshesInViewRef.current = meshesInView;
    const unsubscribeMeshesInView = meshesInView.subscribe(setMeshesInViewState);
    // The placed scans of the caves in view, hung from the same tops as the walls, at the point
    // detail this browser has chosen — read at each load, because the engine takes the detail
    // handed with a load as the budget for every cloud.
    const scansInView = attachScansInView3d(
      engine,
      (caveId) => data.caveSurveyTop(caveId),
      () => pointCloudDetailInForce(useUiPrefsStore.getState().pointDetail, coarsePointer()),
    );
    scansInViewRef.current = scansInView;
    const unsubscribeScansInView = scansInView.subscribe(setScansInViewState);
    const tracks = attachGeofileTracks3d(engine);
    tracksRef.current = tracks;
    const unsubscribeTracks = tracks.subscribe(setTracksState);
    // The tops are read through the loader rather than copied out of it: they change with every
    // load, and a line hung from the tops of a moment ago would drift away from the surveys it
    // joins.
    const approach = attachClosestApproach3d(engine, (caveId) => data.caveSurveyTop(caveId));
    approachRef.current = approach;
    const overburden = attachOverburdenHighlight3d(engine, (caveId) => data.caveSurveyTop(caveId));
    overburdenRef.current = overburden;
    const unsubscribeMesh = mesh.subscribe(setMeshState);
    // Each station's height is the cave's own rule applied to it, against the same top the lines
    // and the walls hang from.
    const photos = attachStationPhotos3d(engine, (caveId) => data.caveSurveyTop(caveId));
    photosRef.current = photos;
    const unsubscribePhotos = photos.subscribe(setPhotosState);
    const unsubscribeState = data.subscribe((next) => {
      setDataState(next);
      // A load is where the survey tops are learned, and both ends of the measured line hang from
      // them. Redrawing here is what keeps the line joined to the surveys rather than floating.
      approach.refresh();
      // The mark on a passage hangs from the same tops for the same reason, and drifts off the
      // passage it belongs to if it is not redrawn with them.
      overburden.refresh();
      // And the walls of the caves in view, each of which usually started arriving before the
      // lines that say where its cave's top is.
      meshesInView.refreshSurveyTops();
      scansInView.refreshSurveyTops();
      // And the places of the photographs, which hang from the same top.
      photos.refreshSurveyTops();
      // Whether there is a cave to frame changes with every load, and only the loader knows.
      setCaveFramable(data.caveBounds() !== undefined);
      // The callout holds what it was handed when the thing was clicked, and a load replaces every
      // one of those with a freshly composed name at wherever the thing now is. Without this, a
      // feature renamed or moved from the panel beside the scene leaves the callout stating the
      // old name at the old place while the panel next to it states the new one. Kept rather than
      // dropped when the thing is no longer among what is drawn: that is what the camera moving
      // away from it looks like, and it is not a reason to take a label down.
      setPicked((current) =>
        current ? (data.currentPick(current) ?? filterLayers3d.currentPick(current) ?? current) : current,
      );
    });

    // Both views keep each other in step over the workspace bus, in references and degrees rather
    // than in cameras — the flat map must never be handed anything from a 3D engine, and this
    // scene must never be handed an OpenLayers view.
    const sync = attachViewSync3d(
      engine,
      {
        current: () => useWorkspaceStore.getState().selection,
        set: (selection) => useWorkspaceStore.getState().setSelection(selection),
      },
      // Read from the store at the moment of each message rather than captured, so that switching
      // coupling never appears in this effect's dependencies. A re-run here detaches the wall mesh
      // and reloads the cave — tens of megabytes of graphics memory released and fetched again —
      // which is far too much to spend on a button press, and would look like the scene breaking.
      // A camera being flown by a flyby is out of the exchange for as long as the flight lasts: the
      // flat map must not chase it round a cave, and must not send it anywhere either.
      {
        followsExtent: () =>
          useWorkspaceStore.getState().scene3dCoupledToMap && !flybyActiveRef.current,
      },
    );
    syncRef.current = sync;

    // Selection is written straight into the workspace store, which is where the flat map writes
    // it too: both views describe what was picked as bare references, so the detail panel does not
    // know or care which one the viewer clicked in. It is announced as well as stored, because a
    // popped-out window has a store of its own that this one cannot reach.
    const unsubscribeClick = engine.onClick((pick) => {
      // A photograph's place opens its photographs and leaves the selection alone: the cave stays
      // the one being looked at, and with it the photographs of every other station of it.
      if (isStationPhotosPickId(pick?.id)) {
        const place = photos.placeOf(pick.id.key);
        if (place) {
          setOpenPhotos({ place, index: 0 });
        }
        return;
      }
      const selection = selectionFromPick(pick);
      useWorkspaceStore.getState().setSelection(selection);
      sync.publishSelection(selection);
      // Kept alongside the selection rather than derived from it: the callout names and points at
      // the thing that was clicked, and the store holds a bare reference with no name and no
      // position in it. A click on empty ground takes the callout down, which is what clicking
      // away means everywhere else.
      setPicked(pickPayload(pick));
    });

    // Hover changes the cursor and names what is under the pointer. The scene throttles the hit
    // test to one per drawn frame and answers nothing at all on a touch device, so this costs one
    // shallow state write per frame while the pointer is over something and nothing otherwise.
    const unsubscribeHover = engine.onHover((pick) => {
      const payload = pickPayload(pick);
      surface.style.cursor = payload || isStationPhotosPickId(pick?.id) ? 'pointer' : '';
      // Only what is named is state, and only when it changes; where the pointer is goes straight
      // to the tooltip. A state write per frame would re-render this whole view per frame, on the
      // main thread the scene is drawn on.
      const named = payload && pick?.screen ? payload : undefined;
      hoverPointer.move(named ? pick?.screen : undefined);
      setHovered((previous) =>
        previous !== undefined && named !== undefined && samePickTarget(previous, named) && previous.label === named.label
          ? previous
          : named,
      );
    });

    // Editing or deleting a feature invalidates what is drawn here. The write happens in the
    // detail panel, which draws nothing itself and must not know which views exist, so it
    // announces and this view refetches the ground it is showing — otherwise a deleted marker
    // stays on screen, and stays clickable, until the camera next moves.
    const unsubscribeChanges = onSurfaceFeaturesChanged(() => {
      data.reload();
      filterLayers3d.reload();
    });

    // What each kind of feature is called is composed into the drawn items as they are built, so
    // features drawn before the catalog answered carry no type name at all — an unnamed sinkhole
    // ends up called "surface features" in every label about it, and stays that way until the
    // camera happens to move. The catalog is a separate request that can answer after the features
    // do, so this reloads them when it lands. The flat map has no equivalent because it composes
    // the same label at the moment the pointer stops on something, by which time the catalog is
    // there; here the label has to be attached to the item, because a hit test runs once per drawn
    // frame and cannot go looking things up.
    const unsubscribeCatalog = onFeatureTypeCatalogChanged(() => data.reload());
    // The entrance markers are images chosen as they are built, so a different choice of symbol
    // arriving with the map's configuration is drawn only once they are built again.
    const unsubscribeEntranceSymbols = onEntranceSymbolsChanged(() => data.reload());

    // The same panel's "zoom to" buttons: while this view is on screen, they move this camera.
    // The two camera members are what lets a saved view remember, and restore, a place underground
    // — the flat map leaves them off, because it has no direction or tilt to save.
    const detachCamera = setActiveViewCamera({
      flyTo: (longitude, latitude, zoom) =>
        engine.flyToZoom(longitude, latitude, zoom, { animate: true }),
      fitGeometry: (geometry) => {
        const bounds = geoJsonBounds(geometry);
        if (bounds) {
          engine.fitBounds(bounds, { animate: true });
        }
      },
      getCamera3D: () => readCamera3D(engine),
      setCamera3D: (state) => {
        // The document being opened says where this camera stands and where the flat map stands,
        // and each is put back by the code reading it — so this move is not the viewer looking
        // somewhere new, and announcing it would send the map off to frame this camera's box
        // instead of the position the same document just gave it.
        sync.muteUntilSettled();
        // Not animated: restoring a saved view is a jump to somewhere else, and an orthographic
        // view restored mid-flight would be sized from where the flight started.
        applyCamera3D(engine, state);
        setCamera(readCamera3D(engine));
      },
      // The factor travels beside the camera. A view being opened sets it for this session and
      // leaves this browser's own preference alone; it is put on the scene at once as well, so a
      // camera restored straight after it is restored at the factor it was written down at. A view
      // written down while a flyby stretches the relief keeps the viewer's factor, not the flyby's.
      getExaggeration3D: () =>
        lookHeldRef.current.relief === undefined ? engine.getVerticalExaggeration() : lookSettingsRef.current.exaggeration,
      setExaggeration3D: (factor) => {
        const carried = readExaggeration(factor) ?? 1;
        useWorkspaceStore.getState().setScene3dExaggerationOfView(carried);
        engine.setVerticalExaggeration(carried);
      },
    });

    const refreshCamera = () => setCamera(readCamera3D(engine));
    const unsubscribeView = engine.onViewChanged(refreshCamera);
    refreshCamera();

    const detachHash = syncUrlHash
      ? attachScene3dHash(engine, { paused: () => flybyActiveRef.current })
      : undefined;

    return () => {
      detachHash?.();
      unsubscribeView();
      detachCamera();
      unsubscribeCatalog();
      unsubscribeEntranceSymbols();
      unsubscribeChanges();
      unsubscribeClick();
      unsubscribeHover();
      sync.detach();
      syncRef.current = null;
      unsubscribeState();
      unsubscribeMesh();
      approach.detach();
      approachRef.current = null;
      overburden.detach();
      overburdenRef.current = null;
      unsubscribeTracks();
      tracks.detach();
      tracksRef.current = null;
      setTracksState(EMPTY_GEOFILE_TRACKS_3D_STATE);
      data.detach();
      dataRef.current = null;
      unsubscribeFilterLayers();
      unsubscribeFlybyFeatureLayers();
      filterLayers3d.detach();
      filterLayersRef.current = null;
      flybyFeatureLayers3d.detach();
      flybyFeatureLayersRef.current = null;
      setFilterLayersFailed({ listed: false, flyby: false });
      // Releases the graphics memory the walls hold; a scene handed back with a mesh still on it
      // would keep tens of megabytes for a view nobody is looking at.
      mesh.detach();
      meshRef.current = null;
      setMeshState(EMPTY_SURVEY_MESH_3D_STATE);
      unsubscribePhotos();
      photos.detach();
      photosRef.current = null;
      setPhotosState(EMPTY_STATION_PHOTOS_3D_STATE);
      setOpenPhotos(null);
      // The same, for as many caves as the view held.
      unsubscribeMeshesInView();
      meshesInView.detach();
      meshesInViewRef.current = null;
      setMeshesInViewState(EMPTY_SURVEY_MESHES_IN_VIEW_3D_STATE);
      unsubscribeScansInView();
      scansInView.detach();
      scansInViewRef.current = null;
      setScansInViewState(EMPTY_SCANS_IN_VIEW_3D_STATE);
      setDataState(EMPTY_CAVE_DATA_3D_STATE);
      setCaveFramable(false);
      setCamera(undefined);
      setHovered(undefined);
      hoverPointer.move(undefined);
      setPicked(undefined);
      surface.style.cursor = '';
    };
  }, [engineVersion, syncUrlHash, showingHere, hoverPointer]);

  // ---- what the chrome over the scene names ----

  /** What the pointer rests on. Where it rests is `hoverPointer`'s, which renders nothing. */
  const [hovered, setHovered] = useState<Scene3DPickPayload>();
  /** What was picked in this scene, until it is dismissed or the selection moves on. */
  const [picked, setPicked] = useState<Scene3DPickPayload>();
  const selection = useWorkspaceStore((s) => s.selection);

  useEffect(() => {
    // The callout comes down when the selection is no longer what it is about — which covers
    // selecting something on the flat map, in a table, or in another window, none of which this
    // view hears about any other way. Dismissing it by hand does not clear the selection: the
    // detail panel beside the scene is still showing the thing, and closing a label is not
    // deselecting.
    setPicked((current) => (pickMatchesSelection(current, selection) ? current : undefined));
  }, [selection]);

  // Both read the scene through the ref rather than closing over it, so they never go stale and
  // never change identity. What has to notice a scene being rebuilt is the *subscription*, and
  // that is handled by remounting the overlay on the counter below rather than by rebuilding
  // these — a subscription taken on a scene that no longer exists would otherwise be held for
  // ever and no frame of the new one would reach the overlay.
  const project = useCallback((position: Scene3DAnchor) => {
    const engine = engineRef.current;
    if (!engine) {
      return undefined;
    }
    // An anchor for something drawn on the ground has no height of its own — nothing that built
    // it could know one — so the scene is asked where the ground is now. Asked on every frame
    // rather than once, because "now" changes: elevation tiles refine after the camera arrives,
    // and an anchor resolved against the coarse surface would sit hundreds of metres off the one
    // that is finally drawn.
    const resolved = position.onGround
      ? { ...position, height: engine.groundHeight(position.longitude, position.latitude) }
      : position;
    return engine.positionToScreen(resolved);
  }, []);

  const subscribeFrames = useCallback(
    (listener: () => void) => engineRef.current?.onBeforeRender(listener) ?? (() => {}),
    [],
  );

  const dismissPicked = useCallback(() => setPicked(undefined), []);

  // ---- keeping the chrome out of the chrome's way ----

  const layerControlsRef = useRef<HTMLDivElement>(null);
  const cameraControlsRef = useRef<HTMLDivElement>(null);

  /**
   * The patch of the view the scene's own controls stand in, so a callout pinned to a cave near
   * that corner is put somewhere else rather than over the buttons.
   *
   * Measured rather than written down: the two groups change size and corner between a mouse and a
   * finger, and a copy of those numbers here would go stale the first time either stylesheet moved.
   * Both are positioned against the same box the overlay covers, so what they report is already in
   * the coordinates the placement works in.
   */
  const controlsArea = useCallback(
    () => boundingRectOf([layerControlsRef.current, cameraControlsRef.current]),
    [],
  );

  const applyPreset = useCallback((preset: Camera3DPreset) => {
    const engine = engineRef.current;
    if (!engine) {
      return;
    }
    // Read, turn, write: the preset is computed from where the camera already is, so it changes
    // the direction the cave is seen from and leaves the viewer where they were standing.
    engine.setCamera(toSceneCamera(presetCamera(preset, readCamera3D(engine))), { animate: true });
    setCamera(readCamera3D(engine));
  }, []);

  /**
   * Switching whether this scene moves with the flat map.
   *
   * Re-coupling brings the SCENE to where the map is, not the other way about. The two have been
   * moving independently and now disagree, and they do not converge on their own — the exchange's
   * existing rule decides it: whoever was already there answers, whoever has just arrived listens,
   * and a camera that went off underground on its own is the one arriving. The store is written
   * first so that the rejoin, which asks the store whether it is allowed to follow, finds the
   * answer it needs.
   */
  const changeCoupling = useCallback(
    (next: boolean) => {
      setScene3dCoupledToMap(next);
      if (next) {
        syncRef.current?.rejoin();
      }
    },
    [setScene3dCoupledToMap],
  );

  const changeProjection = useCallback((projection: Scene3DProjection) => {
    const engine = engineRef.current;
    if (!engine) {
      return;
    }
    engine.setProjection(projection);
    setCamera(readCamera3D(engine));
  }, []);

  // ---- a picture of the view ----

  const [savingImage, setSavingImage] = useState(false);
  /** True when the last picture could not be made, until the next one is asked for. */
  const [imageProblem, setImageProblem] = useState(false);
  // The map's filter refused by the server. Every layer it governs is emptied when that happens,
  // and on a page with no flat map beside it nothing else would say why the scene went blank.
  // Cleared when the filter changes, which is the only thing that can make it run.
  const [filterRefused, setFilterRefused] = useState(false);
  useEffect(() => {
    const offRefusal = onMapFilterRefusal(() => setFilterRefused(true));
    const offChange = onMapFilterChange(() => setFilterRefused(false));
    return () => {
      offRefusal();
      offChange();
    };
  }, []);

  const saveImage = useCallback(() => {
    const engine = engineRef.current;
    if (!engine) {
      return;
    }
    setSavingImage(true);
    setImageProblem(false);
    // Read in the same breath as the frame, so the credits written onto the picture are the ones
    // for the layers that are in it: a basemap switched while the picture is being encoded must
    // not put its name on a frame of the one before.
    const credits = engine.getVisibleCredits();
    void engine
      .captureImage()
      // The frame is the drawing surface alone. The tile sources' credits are page elements
      // beside it, and their licences ask for the credit to travel with the picture.
      .then((frame) => imageWithCredits(frame, credits))
      .then((image) => saveBlob(image, sceneImageFileName(new Date())))
      .then(
        () => setSavingImage(false),
        () => {
          // Said rather than swallowed: a press that produces no file and no word reads as a
          // button that does nothing. Set together with the button being handed back, so the
          // sentence never appears beside a button that still refuses a second press.
          setImageProblem(true);
          setSavingImage(false);
        },
      );
  }, []);

  const fitCave = useCallback(() => {
    const engine = engineRef.current;
    const bounds = dataRef.current?.caveBounds();
    if (engine && bounds) {
      engine.fitBounds(bounds, { animate: true });
      setCamera(readCamera3D(engine));
    }
  }, []);

  const { data: mapConfig } = useMapConfig();
  useEffect(() => {
    if (mapConfig) {
      setEntranceSymbols(mapConfig);
    }
  }, [mapConfig]);
  // This person's own limits for the walls in view, kept in this browser. Read one by one so
  // that an unrelated preference changing does not hand the loader the same numbers again.
  const ownMeshesMinZoom = useUiPrefsStore((s) => s.meshesInViewMinZoom);
  const ownMeshesMaxCaves = useUiPrefsStore((s) => s.meshesInViewMaxCaves);
  const ownMeshesMaxBytes = useUiPrefsStore((s) => s.meshesInViewMaxBytes);
  const ownScansMinZoom = useUiPrefsStore((s) => s.scansInViewMinZoom);
  const ownScansMaxCaves = useUiPrefsStore((s) => s.scansInViewMaxCaves);
  const ownScansMaxBytes = useUiPrefsStore((s) => s.scansInViewMaxBytes);
  const pointDetail = useUiPrefsStore((s) => s.pointDetail);

  // Keyed on the surface as well as on the scene: a mount that takes the surface back attaches
  // fresh loaders, and the one for the walls in view holds nothing at all until it has been told
  // its limits — it has no defaults of its own to fall back on. Keyed on the person's own
  // numbers too, so one changed while the scene is open is in force without a reload.
  useEffect(() => {
    if (mapConfig) {
      dataRef.current?.setLimits(limitsFromMapConfig(mapConfig));
      meshesInViewRef.current?.setLimits(
        meshesInViewLimitsInForce(mapConfig, {
          minZoom: ownMeshesMinZoom,
          maxCaves: ownMeshesMaxCaves,
          maxBytes: ownMeshesMaxBytes,
        }),
      );
      scansInViewRef.current?.setLimits(
        scansInViewLimitsInForce(mapConfig, {
          minZoom: ownScansMinZoom,
          maxCaves: ownScansMaxCaves,
          maxBytes: ownScansMaxBytes,
        }),
      );
    }
  }, [
    mapConfig,
    engineVersion,
    showingHere,
    ownMeshesMinZoom,
    ownMeshesMaxCaves,
    ownMeshesMaxBytes,
    ownScansMinZoom,
    ownScansMaxCaves,
    ownScansMaxBytes,
  ]);

  // The point detail is the engine's, applied to every cloud it holds; changed in Settings while
  // the scene is open, it is in force at once rather than at the next load.
  useEffect(() => {
    engineRef.current?.setPointCloudDetail(pointCloudDetailInForce(pointDetail, coarsePointer()));
  }, [pointDetail, engineVersion, showingHere]);

  // How many times taller than true the scene is drawn: the factor a saved view brought into this
  // session, else this browser's own — or a flyby's, for as long as one holds the relief. Applied
  // again to a scene rebuilt after a lost context, which starts at true height.
  const ownExaggeration = useUiPrefsStore((s) => s.scene3dExaggeration);
  const viewExaggeration = useWorkspaceStore((s) => s.scene3dExaggerationOfView);
  const exaggeration = exaggerationInForce(viewExaggeration, ownExaggeration);
  useEffect(() => {
    engineRef.current?.setVerticalExaggeration(lookHeldRef.current.relief ?? exaggeration);
  }, [exaggeration, engineVersion]);
  // A factor chosen in the panel is this person's own: kept for this browser, and in place of
  // whatever a saved view set for the session. True height is kept as no preference at all.
  const setExaggeration = useCallback((factor: number) => {
    const chosen = readExaggeration(factor) ?? 1;
    useUiPrefsStore.getState().setScene3dExaggeration(chosen === 1 ? undefined : chosen);
    useWorkspaceStore.getState().setScene3dExaggerationOfView(undefined);
  }, []);

  // Above what size a selected cave's walls wait for a yes: this person's own number where they
  // set one, else the installation's, else the default it ships with. Declared after the effect
  // that attaches the loader and before the one that names the cave, so a fresh loader knows the
  // number before it is first asked to fetch anything.
  const ownMeshAskAbove = useUiPrefsStore((s) => s.meshAskAboveBytes);
  const meshAskAbove =
    ownMeshAskAbove ?? mapConfig?.meshAskAboveBytes ?? DEFAULT_MESH_ASK_ABOVE_BYTES;
  useEffect(() => {
    meshRef.current?.setAskAboveBytes(meshAskAbove);
  }, [meshAskAbove, engineVersion, showingHere]);

  // ---- the ground's elevation ----

  /** Why the configured elevation model is not being drawn, when one is configured and is not. */
  /**
   * What is wrong with the elevation source this installation named, and whether a second source
   * was drawn in its place. Two facts rather than one because they answer different people: the
   * problem is for whoever repairs the configuration, the fallback is for whoever is looking at
   * the screen and needs to know whether the ground under the caves is real.
   */
  const [terrainProblem, setTerrainProblem] = useState<{
    problem: TerrainSourceProblem;
    fellBack: boolean;
  }>();
  /**
   * Where surveyed altitudes go. It follows what is actually drawn rather than what is configured:
   * a cave placed at its real altitude over a globe that turned out to have no relief on it would
   * hang a kilometre above the surface, which is the failure the anchoring exists to prevent.
   */
  const [placement, setPlacement] = useState<Altitude3DPlacement>(ANCHORED_TO_SURFACE);

  /**
   * The build the viewer chose to draw the ground from, or undefined for the server's default.
   *
   * Session state and nothing more: not saved with the viewer's layer settings and not written
   * into the URL hash. A build is a thing an installation has today — the next re-bake replaces
   * it — so a choice carried into next week would name ground that no longer exists, and a link
   * carrying one would open for somebody else on a globe they never chose.
   */
  const [terrainChoice, setTerrainChoice] = useState<string>();
  const terrainBuilds = mapConfig?.terrainBuilds ?? NO_TERRAIN_BUILDS;
  const candidates = useMemo(
    () => terrainCandidates(mapConfig, terrainChoice),
    [mapConfig, terrainChoice],
  );
  /** The source actually on the globe; undefined while the ground is the bare ellipsoid. */
  const [drawnTerrain, setDrawnTerrain] = useState<TerrainCandidate3D>();
  /**
   * True from the moment a set of candidates is handed over until one is drawn or all are refused.
   * While it holds, "what is drawn" is not yet an answer: the ground is the bare ellipsoid only
   * because the check has not finished, and anything that compares builds against the drawn one
   * would compare them against nothing and offer the very build about to appear.
   */
  const [terrainResolving, setTerrainResolving] = useState(false);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine) {
      return;
    }
    let cancelled = false;
    // Calls off a check still waiting on a server when the candidates change or the view goes.
    const checks = new AbortController();
    setTerrainProblem(undefined);

    if (candidates.length === 0) {
      void engine.setTerrainSource(undefined);
      setPlacement(ANCHORED_TO_SURFACE);
      setDrawnTerrain(undefined);
      setTerrainResolving(false);
      return;
    }
    setTerrainResolving(true);

    // Refusing an elevation model has to take any model already attached down with it, not merely
    // decline to attach this one. The two states this component holds are a description of what is
    // actually drawn: saying "the ground is a smooth globe" and placing every cave on a smooth
    // globe while the globe still has a hillside on it is the one combination that is wrong in
    // both directions at once — the caves end up a hillside below their own entrance markers, and
    // the sentence on screen sends the operator to look at the wrong thing entirely.
    const refuse = (problem: TerrainSourceProblem) => {
      void engine.setTerrainSource(undefined);
      setTerrainProblem({ problem, fellBack: false });
      setPlacement(ANCHORED_TO_SURFACE);
      setDrawnTerrain(undefined);
      setTerrainResolving(false);
    };

    // In preference order. Without a choice that is what this installation named, then whatever
    // whole pyramid it has of its own; with one it is the chosen build alone, and a build the
    // viewer asked for by name is refused rather than silently replaced when it cannot be read.
    void (async () => {
      // Looked at before the engine is handed it, and this order is the whole point. A pyramid
      // served in a form the engine cannot parse produces a globe with no ground, every tile
      // answering 200 and not one error anywhere — so the only way anybody finds out is to check
      // first and refuse. Refusing leaves the ordinary smooth globe, which works.
      //
      // Every candidate is checked the same way, and the verdict reported is the FIRST one's.
      // That is deliberate: falling back keeps the scene usable, but the thing an operator has to
      // repair is the source they configured, and reporting the fallback's verdict — or none at
      // all, because the fallback worked — is how a broken configuration line survives for months.
      let firstProblem: TerrainSourceProblem | undefined;
      for (const candidate of candidates) {
        const problem = await checkTerrainSource(candidate.url, undefined, checks.signal);
        if (cancelled) {
          return;
        }
        if (problem) {
          firstProblem ??= problem;
          continue;
        }
        try {
          await engine.setTerrainSource({
            url: candidate.url,
            ...(candidate.attribution ? { attribution: candidate.attribution } : {}),
          });
        } catch {
          if (cancelled) {
            return;
          }
          firstProblem ??= 'unreachable';
          continue;
        }
        if (!cancelled) {
          // Only now, and only because the ground is really there: the correction comes from the
          // server, which resolved it from what THIS source says its heights mean. Taking it from
          // the configured source while drawing the fallback's ground is the forty-metre error
          // this whole chain of offsets exists to prevent.
          setPlacement({ absolute: true, offsetM: candidate.surveyHeightOffsetM });
          setDrawnTerrain(candidate);
          setTerrainResolving(false);
          // A source that was fallen back to is still a source that failed. The notice stays up,
          // naming what went wrong with the one the operator has to fix.
          setTerrainProblem(firstProblem ? { problem: firstProblem, fellBack: true } : undefined);
        }
        return;
      }
      if (!cancelled && firstProblem) {
        refuse(firstProblem);
      }
    })();

    return () => {
      cancelled = true;
      checks.abort();
    };
  }, [candidates, engineVersion]);

  // ---- finer ground the camera has wandered into ----

  /** A build worth offering for where the camera now looks; undefined when there is none. */
  const [terrainOffer, setTerrainOffer] = useState<TerrainBuildChoice>();
  // Builds the viewer waved away. A ref rather than state because declining is read inside the
  // settle loop below and must not re-run it; the session forgets them with the page, which is
  // right for an offer about ground that a re-bake may change tomorrow.
  const declinedTerrainRef = useRef(new Set<string>());

  useEffect(() => {
    const engine = engineRef.current;
    // Nothing is offered while the ground is still being resolved: at that moment the globe is
    // bare only because the check has not finished, and every build would look finer than it —
    // including the one about to be drawn, so the scene would open by offering its own ground.
    if (!engine || !showingHere || terrainBuilds.length === 0 || terrainResolving) {
      setTerrainOffer(undefined);
      return;
    }
    // The level of what is drawn, for "finer" to mean anything. The bare ellipsoid has none, and
    // any build improves on it. A configured address that is not one of the builds has an unknown
    // one, and over that nothing is offered: "finer" is a comparison, and there is nothing to
    // compare a build to without saying a pyramid nobody here measured is coarser.
    const drawnDepth = drawnTerrain
      ? terrainBuilds.find((build) => build.id === drawnTerrain.buildId)?.requestedMaxDepth
      : undefined;
    if (drawnTerrain && drawnDepth === undefined) {
      setTerrainOffer(undefined);
      return;
    }
    const consider = () => {
      // The ground under the middle of the screen, or — with sky there — the middle of the ground
      // the view is actually showing, which is the same point the data loaders are driven by.
      const target = engine.getCameraTarget() ?? boundsCentre(engine.getVisibleBounds());
      const excluded = new Set(declinedTerrainRef.current);
      if (terrainChoice) {
        // Never offer what was already chosen: a chosen build that could not be read leaves the
        // bare ellipsoid drawn, and offering it again would be a button that does nothing.
        excluded.add(terrainChoice);
      }
      setTerrainOffer(
        target
          ? finerBuildAt(terrainBuilds, target.longitude, target.latitude, drawnDepth, excluded)
          : undefined,
      );
    };
    // Offered once the camera has come to rest, never while it moves: the same settle the data
    // loaders wait for, so the offer and the data it is about arrive together. Never acted on by
    // itself — a swap reloads the ground mid-pan and changes the vertical datum under the viewer.
    let settleTimer: number | undefined;
    const unsubscribe = engine.onViewChanged(() => {
      window.clearTimeout(settleTimer);
      settleTimer = window.setTimeout(consider, TERRAIN_OFFER_SETTLE_MILLISECONDS);
    });
    consider();
    return () => {
      window.clearTimeout(settleTimer);
      unsubscribe();
    };
  }, [engineVersion, showingHere, terrainBuilds, drawnTerrain, terrainChoice, terrainResolving]);

  const declineTerrainOffer = useCallback(() => {
    if (terrainOffer) {
      declinedTerrainRef.current.add(terrainOffer.id);
      setTerrainOffer(undefined);
    }
  }, [terrainOffer]);

  // Applied through its own effect rather than from the one above, so that a scene rebuilt — or a
  // second view taking the surface over — comes back with the caves where the ground is instead of
  // where the ellipsoid is.
  useEffect(() => {
    placementRef.current = placement;
    dataRef.current?.setAltitudePlacement(placement);
    // The walls follow the same rule as the lines drawn inside them, and follow it at the same
    // moment: a mesh left at the height the bare ellipsoid put it, under ground that has since
    // gained relief, would be buried under its own hillside. Moving it is arithmetic on its
    // anchor, so nothing is fetched again.
    meshRef.current?.setAltitudePlacement(placement);
    photosRef.current?.setAltitudePlacement(placement);
    meshesInViewRef.current?.setAltitudePlacement(placement);
    scansInViewRef.current?.setAltitudePlacement(placement);
    // And the measured line, whose two ends hang from the tops of two different caves under the
    // one rule: left behind, it would join two surveys that had both moved out from under it.
    approachRef.current?.setAltitudePlacement(placement);
    // And the mark on a passage, which hangs from one cave's top under the same rule.
    overburdenRef.current?.setAltitudePlacement(placement);
    // And the tracks from imported files, which go from lying on the smooth globe to sitting at
    // their recorded altitudes on the hillside — a redraw of what is held, nothing fetched.
    tracksRef.current?.setAltitudePlacement(placement);
  }, [placement, engineVersion, showingHere]);

  // Which cave's walls are held. The selection names a cave both when a cave was picked and when
  // one of its entrances was; anything else selects no cave and releases what was held.
  //
  // The top of the cave's survey is passed with it because that is what an anchored rendering
  // hangs a cave from, and the walls and the survey lines of one cave have to hang from the same
  // one. It comes from the camera-driven loader, which is the only thing here that is told it, so
  // it can arrive after the mesh is already drawn — which moves the mesh rather than reloading it.
  const selectedCaveId =
    selection?.kind === 'cave' || selection?.kind === 'entrance' ? selection.caveId : undefined;
  //
  // The walls are one layer asked for in one of two ways, and exactly one loader holds anything
  // at a time. The one being left is told first, so its memory is released before the other
  // starts reading: for a moment in the other order the selected cave's mesh — which can be the
  // fifty-megabyte one — would be on the graphics card twice.
  const meshVisible = overlayVisible[SURVEY_MESH_LAYER_ID] ?? true;
  const wallsMode = useWorkspaceStore((s) => s.scene3dWallsMode);
  // Written while rendering so every effect below, and a flyby between renders, reads the settings
  // of this render and not the one before.
  lookSettingsRef.current = {
    catalog: layers ?? NO_CATALOG,
    activeBaseId,
    baseOpacity,
    overlayVisible,
    overlayOpacity,
    visibleTileOverlayIds,
    tileOverlayOpacity,
    rasters,
    visibleRasterIds,
    rasterOpacity,
    geofiles,
    visibleGeofileIds,
    filterLayers,
    unreadableFilterLayers,
    surfaceMode,
    wallsMode,
    exaggeration,
  };
  const setWallsMode = useWorkspaceStore((s) => s.setScene3dWallsMode);
  const estimatedPassages = useWorkspaceStore((s) => s.scene3dEstimatedPassages);
  const setEstimatedPassages = useWorkspaceStore((s) => s.setScene3dEstimatedPassages);
  // Passages drawn at an estimated size: shown or not, and in which colour, in every mesh held —
  // a restyle of what is on the card, never a reload.
  useEffect(() => {
    engineRef.current?.setEstimatedPassages(estimatedPassages);
  }, [estimatedPassages, engineVersion]);
  useEffect(() => {
    const mesh = meshRef.current;
    const meshesInView = meshesInViewRef.current;
    if (!mesh || !meshesInView) {
      return;
    }
    // The viewer's switch, unless a flyby has shown or hidden the walls.
    const wallsShown = switchedOn(lookSettingsRef.current, lookHeldRef.current, 'walls');
    const everyCaveInView = wallsShown && wallsMode === 'inView';
    if (!everyCaveInView) {
      meshesInView.setActive(false);
    }
    mesh.setVisible(wallsShown && wallsMode === 'selected');
    mesh.setCave(
      selectedCaveId,
      selectedCaveId ? dataRef.current?.caveSurveyTop(selectedCaveId) : undefined,
    );
    meshesInView.setSelectedCave(selectedCaveId);
    meshesInView.setActive(everyCaveInView);
  }, [selectedCaveId, meshVisible, wallsMode, dataState, engineVersion, showingHere]);

  // The placed scans of the caves in view: one layer, on by default, released whole when it is
  // switched off because a tileset's cache is graphics memory like a mesh is.
  const scansVisible = overlayVisible[SCANS_IN_VIEW_LAYER_ID] ?? true;
  useEffect(() => {
    const scansInView = scansInViewRef.current;
    if (!scansInView) {
      return;
    }
    scansInView.setSelectedCave(selectedCaveId);
    scansInView.setActive(switchedOn(lookSettingsRef.current, lookHeldRef.current, 'scans'));
  }, [selectedCaveId, scansVisible, engineVersion, showingHere]);

  // The photographs of the selected cave, on by default like its walls and switched in the same
  // list. Only the selected cave's: reading every link of every cave in a view is not a cost to
  // pay for markers somebody may never press.
  const photosVisible = overlayVisible[STATION_PHOTOS_SOURCE_ID] ?? true;
  useEffect(() => {
    const photos = photosRef.current;
    if (!photos) {
      return;
    }
    photos.setVisible(switchedOn(lookSettingsRef.current, lookHeldRef.current, 'photos'));
    photos.setCave(selectedCaveId);
  }, [selectedCaveId, photosVisible, engineVersion, showingHere]);

  // Declared after the loader is attached, and keyed on the same counter, so a scene that is
  // rebuilt comes back with the settings the viewer had rather than with the defaults.
  useEffect(() => {
    const data = dataRef.current;
    if (!data) {
      return;
    }
    drawCaveDataLayers(data, lookSettingsRef.current, lookHeldRef.current);
  }, [overlayVisible, overlayOpacity, engineVersion]);

  // Keyed on the same counter the loader is attached on, so a rebuilt scene comes back with them.
  useEffect(() => {
    const handle = filterLayersRef.current;
    if (handle) {
      drawFilterLayers(handle, lookSettingsRef.current, lookHeldRef.current);
    }
  }, [filterLayers, unreadableFilterLayers, overlayOpacity, engineVersion, showingHere]);

  // A flyby's own layers, drawn again into a rebuilt scene for as long as the flyby holds them.
  useEffect(() => {
    const handle = flybyFeatureLayersRef.current;
    if (handle) {
      drawFeatureLayers(handle, lookHeldRef.current);
    }
  }, [engineVersion, showingHere]);

  // Which files are drawn, keyed on the same counters the loader is attached on, so a rebuilt
  // scene — or a mount that takes the surface back — comes up with the viewer's files on it.
  useEffect(() => {
    const tracks = tracksRef.current;
    if (tracks) {
      drawTracks(tracks, lookSettingsRef.current, lookHeldRef.current);
    }
  }, [geofiles, visibleGeofileIds, engineVersion, showingHere]);

  // Each file's fade, read from under the key the flat map keeps it by — the file's own id, which
  // is how that map stores every imported file's fade beside the built-in overlays'. Applied to
  // every listed file and not only the drawn ones, so a file turned on later comes up at the fade
  // it was set.
  useEffect(() => {
    const tracks = tracksRef.current;
    if (tracks) {
      drawTracks(tracks, lookSettingsRef.current, lookHeldRef.current);
    }
  }, [geofiles, overlayOpacity, engineVersion, showingHere]);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine) {
      return;
    }
    engine.setSurfaceMode(lookHeldRef.current.surface ?? surfaceMode);
    // The scene decides for itself whether the cutaway is worth drawing from where the camera is
    // standing, and changes its mind as the camera moves, so what it is doing is subscribed to
    // rather than assumed from what was asked for.
    setSurfaceState(engine.getSurfaceState());
    return engine.onSurfaceStateChanged(setSurfaceState);
  }, [surfaceMode, engineVersion]);

  if (!webGl2) {
    return (
      <div className="scene3d-wrap" style={{ height }} data-testid="scene3d-unsupported">
        <Result
          status="warning"
          title={t('scene3d.unsupportedTitle')}
          subTitle={t('scene3d.unsupportedHint')}
          extra={<Link to="/map">{t('scene3d.openFlatMap')}</Link>}
        />
      </div>
    );
  }

  // Two things the viewer would otherwise have to guess at: caves the server refused to send at
  // this zoom, and caves it could only send as flat outlines. Both are ordinary answers rather
  // than failures, so they are stated quietly rather than raised as errors.
  // A cutaway the camera has taken away is the third: the viewer asked for it, the control still
  // says so, and without a word here the scene would simply look as if the setting had been
  // ignored. Which word depends on why, because the way out of one reason is not the way out of
  // the other. The panel explains the reasons a cutaway was never drawn at all.

  // The walls of the selected cave are the fifth, and the only one that is about waiting. They are
  // the one thing this scene draws that a viewer waits for, and the wait belongs where it can be
  // seen without being looked for: the full status line lives in the layer panel, but that panel
  // opens on a click, so a viewer who picks a cave with a fifty-megabyte mesh would otherwise
  // watch an unchanged scene for several seconds with nothing to say why — and a mesh that failed
  // to arrive would look exactly like a cave nobody has surveyed walls for. Only the two states
  // worth interrupting a viewer for are said out here; the panel says the rest.
  const meshNotice = () => {
    switch (meshState.status) {
      case 'looking':
        return t('scene3d.meshLooking');
      case 'loading':
        return meshProgressMessage(meshState, i18n.language, t);
      case 'failed':
        return meshState.message
          ? t('scene3d.meshFailedBecause', { reason: meshState.message })
          : t('scene3d.meshFailed');
      default:
        // 'asking' is said by its own notice below, which carries the button that answers it.
        return undefined;
    }
  };
  /** True while the walls are still on their way, which is a wait like any other data wait. */
  const meshLoading =
    meshState.status === 'looking' ||
    meshState.status === 'loading' ||
    meshesInViewState.listing ||
    meshesInViewState.loading > 0 ||
    scansInViewState.listing ||
    scansInViewState.loading > 0;

  // The walls of the caves in view are said out here whenever what is drawn is less than that:
  // nothing because the view is too wide, some because a limit was reached, or not yet. A subset
  // with nothing said reads as "these are the caves that have walls", which is the one thing this
  // mode must never let a viewer conclude.
  const meshesInViewNotice = meshesInViewNeedsNotice(meshesInViewState)
    ? meshesInViewMessage(meshesInViewState, t)
    : undefined;

  const scansInViewNotice = scansInViewNeedsNotice(scansInViewState) ? scansInViewMessage(scansInViewState, t) : undefined;

  // What the scene says about the data in view is information, and a reader who has read it may
  // put it away for the rest of the visit: it otherwise covers the bottom of a narrow pane for as
  // long as the scene is open. Problems, a refused filter and the relief notice are not offered
  // that — they say the picture is not what it appears to be.
  const informational = [
    { id: 'meshesInView', text: meshesInViewNotice },
    { id: 'scansInView', text: scansInViewNotice },
    {
      id: 'centerlinesWithheld',
      text: dataState.withheldCount > 0 ? t('map.centerlinesWithheld', { count: dataState.withheldCount }) : undefined,
    },
    {
      id: 'centerlinesFlat',
      text: dataState.flatCount > 0 ? t('scene3d.centerlinesFlat', { count: dataState.flatCount }) : undefined,
    },
  ].filter(
    (notice): notice is { id: string; text: string } =>
      notice.text !== undefined && !dismissedNotices.has(notice.id),
  );

  const notices = [
    meshNotice(),
    // A layer the server cut off at its per-request limit. Without this the scene showing fewer
    // features than the flat map cannot be told from a request that simply stopped.
    dataState.surfaceFeaturesCappedAt > 0
      ? t('scene3d.surfaceFeaturesCapped', {
          limit: dataState.surfaceFeaturesCappedAt.toLocaleString(i18n.language),
        })
      : undefined,
    dataState.entrancesCappedAt > 0
      ? t('scene3d.entrancesCapped', {
          limit: dataState.entrancesCappedAt.toLocaleString(i18n.language),
        })
      : undefined,
    surfaceState?.pausedBy ? t(cutawayPauseMessage(surfaceState.pausedBy)) : undefined,
    // The fourth is not about the data at all: this installation was configured with an elevation
    // model that cannot be drawn, and the globe a viewer is looking at is the smooth one. Said
    // here because there is nowhere else it would ever show up.
    terrainProblem
      ? t(terrainProblemMessage(terrainProblem.problem, terrainProblem.fellBack))
      : undefined,
    imageProblem ? t('scene3d.saveImageFailed') : undefined,
    filterRefused ? t('mapFilter.refused') : undefined,
    revealProblem ? t(revealProblem) : undefined,
    // Said for as long as heights are not drawn true, because a stretched hillside looks like a
    // real one: somebody judging a slope off the screen has to know.
    exaggeration !== 1
      ? t('scene3d.relief.notice', { factor: formatExaggeration(exaggeration, i18n.language) })
      : undefined,
  ].filter((notice): notice is string => notice !== undefined);

  return (
    <div className="scene3d-wrap" ref={wrapRef} style={{ height }}>
      {status === 'loading' && <Scene3DLoading />}
      {/* Said in the reader's language, with the browser's own words kept small beneath for
          whoever is asked about it. Trying again starts the view afresh, as after a failed
          download: what refused it may have let go meanwhile. */}
      {status === 'error' && !downloadFailed && (
        <Alert
          type="error"
          showIcon
          data-testid="scene3d-start-failed"
          title={t('scene3d.startFailed')}
          description={
            <>
              <Typography.Paragraph style={{ marginBottom: 4 }}>{t('scene3d.startFailedHint')}</Typography.Paragraph>
              {errorDetail && (
                <Typography.Text type="secondary" code className="hint-text">
                  {errorDetail}
                </Typography.Text>
              )}
            </>
          }
          action={
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
              <Button
                size="small"
                type="primary"
                data-testid="scene3d-start-retry"
                onClick={() => setRebuildToken((token) => token + 1)}
              >
                {t('common.retry')}
              </Button>
              <Button size="small" onClick={() => window.location.reload()}>
                {t('errorBoundary.reload')}
              </Button>
            </div>
          }
        />
      )}
      {/* Not an error of the view: its code did not arrive. Trying again starts the view afresh and
          asks for the code once more; reloading is the answer when the installation was updated
          meanwhile. The browser's own words stay, small, for whoever is asked about it. */}
      {status === 'error' && downloadFailed && (
        <Alert
          type="warning"
          showIcon
          data-testid="scene3d-download-failed"
          title={t('scene3d.downloadFailedTitle')}
          description={
            <>
              <Typography.Paragraph style={{ marginBottom: 4 }}>{t('scene3d.downloadFailedHint')}</Typography.Paragraph>
              <Typography.Text type="secondary" code className="hint-text">
                {errorDetail}
              </Typography.Text>
            </>
          }
          action={
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
              <Button
                size="small"
                type="primary"
                data-testid="scene3d-download-retry"
                onClick={() => setRebuildToken((token) => token + 1)}
              >
                {t('scene3d.downloadFailedRetry')}
              </Button>
              <Button size="small" onClick={() => window.location.reload()}>
                {t('errorBoundary.reload')}
              </Button>
            </div>
          }
        />
      )}
      {/* The scene has already been rebuilt once for this and lost the context again, so the view
          stops rather than flickering: a rebuild loop looks like a frozen application and empties
          a phone's battery. Reloading is offered as a control because the alternative is a viewer
          working out for themselves that a page which otherwise looks alive needs it. */}
      {status === 'contextLost' && (
        <Alert
          type="warning"
          showIcon
          data-testid="scene3d-context-lost"
          title={t('scene3d.contextLostTitle')}
          description={t('scene3d.contextLostHint')}
          action={
            <Button size="small" onClick={() => window.location.reload()}>
              {t('scene3d.contextLostReload')}
            </Button>
          }
        />
      )}
      {/* The window's drawing surface is moved into this element while this view is showing the
          scene; React never touches what is inside it. */}
      <div
        ref={slotRef}
        className="scene3d-canvas"
        data-testid="scene3d-container"
        style={{ display: status === 'error' || status === 'contextLost' ? 'none' : undefined }}
      />
      {!showingHere && status !== 'error' && (
        <div className="scene3d-elsewhere" data-testid="scene3d-elsewhere">
          <Typography.Text type="secondary">{t('scene3d.showingElsewhere')}</Typography.Text>
        </div>
      )}
      {/* Over the scene, under nothing: what the pointer is on and what was picked, drawn as
          elements rather than into the canvas so they are translated, themed and readable. */}
      {status === 'ready' && showingHere && (
        <Scene3DOverlay
          key={engineVersion}
          hovered={hovered}
          hoverPointer={hoverPointer}
          selected={picked}
          project={project}
          subscribeFrames={subscribeFrames}
          onDismissSelection={dismissPicked}
          controlsArea={controlsArea}
        />
      )}
      {status === 'ready' && showingHere && camera && (
        <Scene3DCameraControls
          containerRef={cameraControlsRef}
          activePreset={activePreset(camera)}
          onPreset={applyPreset}
          projection={camera.projection}
          onProjectionChange={changeProjection}
          onFitCave={fitCave}
          fitDisabled={!caveFramable}
          coupled={scene3dCoupledToMap}
          onCoupledChange={changeCoupling}
          onSaveImage={saveImage}
          savingImage={savingImage}
          flybyOpen={flybyOpen}
          // Closing from the toolbar goes through the tool's own close, which asks about unsaved
          // changes; with the tool not mounted there is nothing to ask about.
          onFlybyOpenChange={(next) => {
            if (!next && flybyCloseRequest.current) {
              flybyCloseRequest.current();
            } else {
              setFlybyOpen(next);
            }
          }}
        />
      )}
      {status === 'ready' && showingHere && flybyOpen && (
        <Scene3DFlyby
          scene={flybyScene}
          selection={selection}
          onActiveChange={changeFlybyActive}
          onClose={() => setFlybyOpen(false)}
          closeRequest={flybyCloseRequest}
        />
      )}
      {/* Gated on the scene alone. Only the basemap section of the panel is about the layer
          catalog; the layer switches, the fades and the surface mode are about the scene, and an
          installation whose catalog is unreadable — or merely slow — must not lose the controls
          this view is driven by along with it. */}
      {status === 'ready' && showingHere && (
        <div className="scene3d-controls" ref={layerControlsRef}>
          <Popover
            trigger="click"
            placement="bottomRight"
            title={t('map.layersTitle')}
            content={
              <Scene3DLayerPanel
                layers={layers ?? []}
                imageryStatus={imageryStatus}
                activeBaseId={activeBaseId}
                onBaseChange={setActiveBaseId}
                baseOpacity={baseOpacity}
                onBaseOpacityChange={setBaseOpacity}
                visibleTileOverlayIds={visibleTileOverlayIds}
                onTileOverlayVisibleChange={setTileOverlayVisible}
                tileOverlayOpacity={tileOverlayOpacity}
                onTileOverlayOpacityChange={setTileOverlayOpacity}
                rasters={rasters}
                visibleRasterIds={visibleRasterIds}
                onRasterVisibleChange={setRasterVisible}
                overlayVisible={overlayVisible}
                onOverlayVisibleChange={setOverlayVisible}
                overlayOpacity={overlayOpacity}
                onOverlayOpacityChange={setOverlayOpacity}
                geofiles={geofiles}
                visibleGeofileIds={visibleGeofileIds}
                onGeofileVisibleChange={setGeofileVisible}
                onGeofileOpacityChange={setOverlayOpacity}
                meshVisible={meshVisible}
                onMeshVisibleChange={(visible) => setOverlayVisible(SURVEY_MESH_LAYER_ID, visible)}
                photosVisible={photosVisible}
                onPhotosVisibleChange={(visible) => setOverlayVisible(STATION_PHOTOS_SOURCE_ID, visible)}
                photosState={photosState}
                wallsMode={wallsMode}
                onWallsModeChange={setWallsMode}
                estimatedPassages={estimatedPassages}
                onEstimatedPassagesChange={setEstimatedPassages}
                meshState={meshState}
                meshesInViewState={meshesInViewState}
                scansVisible={scansVisible}
                onScansVisibleChange={(visible) => setOverlayVisible(SCANS_IN_VIEW_LAYER_ID, visible)}
                scansInViewState={scansInViewState}
                terrainBuilds={terrainBuilds}
                terrainConfigured={mapConfig?.terrain?.origin === 'configured'}
                terrainChoice={terrainChoice}
                onTerrainChoiceChange={setTerrainChoice}
                surfaceMode={surfaceMode}
                onSurfaceModeChange={setSurfaceMode}
                surfaceState={surfaceState}
                exaggeration={exaggeration}
                onExaggerationChange={setExaggeration}
              />
            }
          >
            {/* Held while a flyby has the camera: the layers are the flyby's to show for as long as
                it flies, and a switch thrown under it would be undone by its next moment. */}
            <Button
              size="small"
              icon={<LayoutOutlined />}
              aria-label={t('map.layersTitle')}
              title={flybyActive ? t('flyby.layersHeld') : undefined}
              disabled={flybyActive}
              data-testid="scene3d-layers-trigger"
            />
          </Popover>
        </div>
      )}
      {/* Settles to "idle" once every request of a load has answered, which is the only signal
          from outside that the view has finished filling itself in. */}
      <div
        className="scene3d-data-state"
        data-testid="scene3d-data"
        data-loading={dataState.loading || meshLoading || tracksState.loading ? 'true' : 'false'}
        data-loaded={dataLoadedOnce ? 'true' : 'false'}
      >
        {informational.map((notice) => (
          <span key={notice.id} className="scene3d-notice scene3d-notice-offer" data-notice={notice.id}>
            {notice.text}
            <Button
              size="small"
              type="text"
              icon={<CloseOutlined />}
              aria-label={t('scene3d.dismissNotice')}
              title={t('scene3d.dismissNotice')}
              onClick={() => dismissNotice(notice.id)}
            />
          </span>
        ))}
        {notices.map((notice) => (
          <span key={notice} className="scene3d-notice">
            {notice}
          </span>
        ))}
        {/* A load that failed keeps what was drawn before it, so the view can be missing caves
            with nothing on screen to show it; said, with the one thing that can help. */}
        {dataState.loadFailed && !dataState.loading && (
          <span className="scene3d-notice scene3d-notice-offer" data-testid="scene3d-data-failed">
            {t('scene3d.dataFailed')}
            <Button size="small" type="link" onClick={() => dataRef.current?.reload()}>
              {t('scene3d.tryAgain')}
            </Button>
          </span>
        )}
        {tracksState.loadFailed && !tracksState.loading && (
          <span className="scene3d-notice scene3d-notice-offer" data-testid="scene3d-tracks-failed">
            {t('scene3d.tracksFailed')}
            <Button size="small" type="link" onClick={() => tracksRef.current?.reload()}>
              {t('scene3d.tryAgain')}
            </Button>
          </span>
        )}
        {layerReads.failed && (
          <span className="scene3d-notice scene3d-notice-offer" data-testid="scene3d-layers-failed">
            {t('scene3d.layersFailed')}
            {!isSettledRefusal(layerReads.error) && (
              <Button size="small" type="link" onClick={layerReads.retry}>
                {t('scene3d.tryAgain')}
              </Button>
            )}
          </span>
        )}
        {(filterLayersFailed.listed || filterLayersFailed.flyby) && (
          <span className="scene3d-notice scene3d-notice-offer" data-testid="scene3d-filter-layers-failed">
            {t('scene3d.filterLayersFailed')}
            <Button
              size="small"
              type="link"
              onClick={() => {
                filterLayersRef.current?.reload();
                flybyFeatureLayersRef.current?.reload();
              }}
            >
              {t('scene3d.tryAgain')}
            </Button>
          </span>
        )}
        {/* The one notice with something to press. Offered, never done: the viewer decides whether
            the ground under them is reloaded and the surveys re-hung from a different surface,
            and a build waved away stays away for the session. */}
        {/* Walls large enough to be a cost on a metered connection: their size is said and the
            download waits for a yes. Nothing is fetched until it is pressed. */}
        {/* Not while a flyby has the camera: it asked once for its whole route, and a no is kept. */}
        {meshState.status === 'asking' && meshState.meshSizeBytes !== undefined && !flybyActive && (
          <span className="scene3d-notice scene3d-notice-offer" data-testid="scene3d-mesh-ask">
            {t('scene3d.meshAsk', { size: formatSize(meshState.meshSizeBytes) })}
            <Button
              size="small"
              type="link"
              onClick={() => meshRef.current?.confirmDownload()}
              data-testid="scene3d-mesh-ask-download"
            >
              {t('scene3d.meshAskDownload')}
            </Button>
          </span>
        )}
        {terrainOffer && (
          <span
            className="scene3d-notice scene3d-notice-offer"
            data-testid="scene3d-terrain-offer"
          >
            {t('scene3d.terrainFinerOffer')}
            <Button size="small" type="link" onClick={() => setTerrainChoice(terrainOffer.id)}>
              {t('scene3d.terrainFinerDraw')}
            </Button>
            <Button size="small" type="text" onClick={declineTerrainOffer}>
              {t('scene3d.terrainFinerDismiss')}
            </Button>
          </span>
        )}
      </div>
      {/* The photographs of the place whose marker was pressed, paged through as one set: what
          somebody linked to that one station, so moving through it is moving through the
          photographs of one place. Only the renderings the reader is entitled to are offered, as
          in the survey viewer — the download refuses itself. */}
      {openPhotos && (
        <Lightbox
          photos={openPhotos.place.pictures.map((entry) => ({
            documentId: entry.documentId ?? entry.url,
            title: t('caveview.stationPicture'),
            previewUrl: entry.url,
            caption: entry.caption,
          }))}
          index={openPhotos.index}
          onClose={() => setOpenPhotos(null)}
          onIndexChange={(index) => setOpenPhotos({ ...openPhotos, index })}
        />
      )}
    </div>
  );
}

/**
 * The smallest box holding all of these elements, in the coordinates of the box they are
 * positioned against, or nothing when none of them is on screen.
 *
 * Offsets rather than a client rectangle: everything here is positioned against the same element
 * the overlay covers, so its offsets are already measured from the corner the overlay measures
 * from, and reading them costs no extra conversion and no knowledge of where the page has been
 * scrolled to.
 */
/**
 * Where the pointer rests over the scene, kept outside React: the tooltip reads it when it is placed
 * and is told when it moves, so a pointer moving over the same thing re-renders nothing at all.
 */
function createHoverPointer() {
  let at: Scene3DScreenPosition | undefined;
  const listeners = new Set<() => void>();
  return {
    read: () => at,
    subscribe(listener: () => void) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    move(next: Scene3DScreenPosition | undefined) {
      at = next;
      for (const listener of [...listeners]) {
        listener();
      }
    },
  };
}

function boundingRectOf(elements: readonly (HTMLElement | null)[]): OverlayRect | undefined {
  let left = Number.POSITIVE_INFINITY;
  let top = Number.POSITIVE_INFINITY;
  let right = Number.NEGATIVE_INFINITY;
  let bottom = Number.NEGATIVE_INFINITY;
  for (const element of elements) {
    if (!element || element.offsetWidth === 0 || element.offsetHeight === 0) {
      continue;
    }
    left = Math.min(left, element.offsetLeft);
    top = Math.min(top, element.offsetTop);
    right = Math.max(right, element.offsetLeft + element.offsetWidth);
    bottom = Math.max(bottom, element.offsetTop + element.offsetHeight);
  }
  return Number.isFinite(left)
    ? { leftPixels: left, topPixels: top, widthPixels: right - left, heightPixels: bottom - top }
    : undefined;
}
