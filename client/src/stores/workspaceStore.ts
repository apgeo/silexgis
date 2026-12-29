// SPDX-License-Identifier: AGPL-3.0-or-later
import { create } from 'zustand';
import type { CatchmentQuestion, TerrainFlowProduct } from '../api/hooks/terrainFlow.ts';
import type { ClusterCell } from '../geo/cluster.ts';
import type { FilterDocument } from '../filters/types.ts';
import type { FilterLayerSpec } from '../map/filterLayerList.ts';
import type { Scene3DSurfaceMode } from '../scene3d/scene3dEngine.ts';
import type { SurveyWalls3DMode } from '../scene3d/surveyMeshesInView3d.ts';
import {
  DEFAULT_ESTIMATED_PASSAGES_DISPLAY,
  type EstimatedPassagesDisplay,
} from '../scene3d/estimatedPassages.ts';

// Workspace UI state: serializable, carries references (ids),
// never entity payloads — panels fetch their own data through TanStack Query.
export interface EntranceSelection {
  kind: 'entrance';
  entranceId: string;
  caveId: string;
}

export interface FeatureSelection {
  kind: 'feature';
  featureId: string;
}

/** Cave picked without a specific entrance (e.g. from a popped-out registry). */
export interface CaveSelection {
  kind: 'cave';
  caveId: string;
}

/** A low-zoom entrance cluster: the panel lists its members from the server. */
export interface ClusterSelection {
  kind: 'cluster';
  lon: number;
  lat: number;
  count: number;
  /** Map zoom at click time — where "zoom here" starts from. */
  zoom: number;
  /** The lattice cell the server summed this cluster over; its members are listed from it. */
  cell: ClusterCell;
  /**
   * The saved filter whose layer drew this cluster, when it was a filter layer's: its members are
   * then that filter's, not the main layer's.
   */
  savedFilterId?: string;
}

/** A trip picked off the map layer; the card fetches the trip and links to its page. */
export interface TripSelection {
  kind: 'trip';
  tripId: string;
}

export type WorkspaceSelection =
  | EntranceSelection
  | FeatureSelection
  | CaveSelection
  | ClusterSelection
  | TripSelection;

/** One member of a multi-selection: a reference, never a payload, like everything else here. */
export interface SelectedRef {
  kind: 'feature' | 'cave' | 'entrance';
  id: string;
}

/**
 * A list's result, as the working set remembers it. `document` is the filter the list ran, or
 * null when nothing can describe the result as a saved filter (an unfiltered list, or one cut to
 * the map's window — a saved filter never stores a place). `total` is the number of rows the list
 * found for this reader, which is never a count that includes rows they may not read.
 */
export interface SelectionSetSource {
  document: FilterDocument | null;
  total: number;
}

interface WorkspaceState {
  selection: WorkspaceSelection | null;
  setSelection: (selection: WorkspaceSelection | null) => void;
  /**
   * Several objects picked at once — a modifier-click on the map, or ticking rows in the list.
   * Ids only, capped, because a panel showing what they have in common asks the server rather
   * than holding entities here.
   */
  selectionSet: SelectedRef[];
  setSelectionSet: (refs: SelectedRef[]) => void;
  toggleInSelectionSet: (ref: SelectedRef) => void;
  clearSelectionSet: () => void;
  /**
   * What produced the working set, when a list's whole result was put there at once: the filter
   * it ran and how many rows it found. Any change made to the set by hand clears it, because the
   * set then no longer is that result and saving "the filter that produced it" would save a
   * different question.
   */
  selectionSetSource: SelectionSetSource | null;
  setSelectionSetFromResult: (refs: SelectedRef[], source: SelectionSetSource) => void;
  /**
   * How many objects the working set holds at most: the installation's setting, published in the
   * map configuration, and `DEFAULT_SELECTION_SET_MAX` until that has been read. The server bounds
   * the summary's request by the same number, so the two cannot disagree once it has arrived.
   */
  selectionSetMax: number;
  /** Takes the installation's ceiling; a set already larger is cut to it. */
  setSelectionSetMax: (max: number) => void;
  /**
   * The layers drawn from saved filters, in the map page's order. Held here rather than in the
   * page so the 3D scene beside the map draws the same layers, in the same colours and symbols,
   * switched on and off together.
   */
  filterLayers: FilterLayerSpec[];
  setFilterLayers: (next: FilterLayerSpec[] | ((current: FilterLayerSpec[]) => FilterLayerSpec[])) => void;
  /**
   * The saved filters, lower-cased, whose layers draw nothing because the filter cannot be run for
   * this person — decided by the map page from the saved-filter list and the server's refusals.
   */
  unreadableFilterLayers: string[];
  setUnreadableFilterLayers: (ids: string[]) => void;
  /**
   * Recently selected objects, so following a link and coming back is one press.
   *
   * Recorded inside `setSelection` rather than by whoever calls it: map clicks, the bus, the
   * in-view list and deep links all set a selection, and a history that only some of them wrote
   * to would skip exactly the steps somebody wants to go back through.
   */
  selectionHistory: WorkspaceSelection[];
  selectionCursor: number;
  goBackSelection: () => void;
  goForwardSelection: () => void;
  canGoBackSelection: () => boolean;
  canGoForwardSelection: () => boolean;
  /** Geofile overlays currently shown on the map (ids only). */
  visibleGeofileIds: string[];
  setGeofileVisible: (id: string, visible: boolean) => void;
  /**
   * Tile overlays from the layer catalogue that are drawn on top of the basemap (catalogue ids),
   * with per-layer opacity. Several at once, unlike the basemap: hiking routes and ski routes over
   * one topographic map are three answers about one place, and picking between them defeats the
   * point of having them.
   */
  visibleTileOverlayIds: number[];
  setTileOverlayVisible: (id: number, visible: boolean) => void;
  tileOverlayOpacity: Record<number, number>;
  setTileOverlayOpacity: (id: number, opacity: number) => void;
  /**
   * Whether labels and markers that would land on top of each other are thinned out.
   *
   * On by default, because the case it answers is the ordinary one — a few thousand imported
   * waypoints, whose names at any zoom that shows the whole file are a grey smear. Off is a real
   * choice rather than a debugging aid: somebody checking that every station in a file arrived
   * needs every name on screen at once, however ugly, and a view that quietly drops some of them
   * cannot answer that question at all.
   */
  declutterLabels: boolean;
  setDeclutterLabels: (value: boolean) => void;
  /** Georeferenced raster overlays shown on the map, with per-map opacity overrides. */
  visibleRasterIds: string[];
  setRasterVisible: (id: string, visible: boolean) => void;
  rasterOpacity: Record<string, number>;
  setRasterOpacity: (id: string, opacity: number) => void;
  /**
   * The computed pictures of the ground shown on the map. Kept apart from the uploaded rasters
   * above because the two are different things: one is a file somebody put on the map, the other
   * is drawn by the server from an elevation build and goes out of date when that build does.
   */
  visibleTerrainDerivativeIds: string[];
  setTerrainDerivativeVisible: (id: string, visible: boolean) => void;
  /**
   * Draws one computed picture where others were: they are switched off, and it takes over the
   * transparency of the one that was showing. With null nothing is drawn in their place.
   */
  swapTerrainDerivative: (shownId: string | null, hiddenIds: string[]) => void;
  /**
   * The cave-potential maps shown on the map. Session state only: a result is listed for a reader
   * under a rule the server re-asks at every reading, so which of them were on is not something a
   * saved view should carry to another reader.
   */
  visibleCavePotentialIds: string[];
  setCavePotentialVisible: (id: string, visible: boolean) => void;
  /**
   * The water-flow runs on the map, each with the one picture of it that is shown. Session state
   * only, for the reason above.
   */
  terrainFlowPictures: Record<string, TerrainFlowProduct>;
  setTerrainFlowPicture: (id: string, product: TerrainFlowProduct | null) => void;
  /** The place whose catchment is being looked at on the map, asked for there or on a feature's page. */
  catchmentQuestion: CatchmentQuestion | null;
  askCatchment: (question: CatchmentQuestion | null) => void;
  /**
   * Per-overlay opacity (0..1) for the built-in vector overlays (keyed by their layer id:
   * 'entrances', 'surface-features', 'centerlines') and for each geofile (keyed by geofile
   * id). A missing key means fully opaque. Rasters keep their own `rasterOpacity`.
   */
  overlayOpacity: Record<string, number>;
  setOverlayOpacity: (key: string, opacity: number) => void;
  /**
   * Whether each built-in vector overlay is drawn, keyed exactly as `overlayOpacity` is. A
   * missing key means shown, so nothing has to enumerate the overlays to start from a sane view.
   */
  overlayVisible: Record<string, boolean>;
  setOverlayVisible: (key: string, visible: boolean) => void;
  /**
   * How the 3D scene draws the ground over a cave: 'overlay' shows the survey through it,
   * 'cutaway' removes the ground above the cave instead. Session state rather than a stored
   * preference — it belongs to the view being worked in, not to the browser.
   */
  scene3dSurfaceMode: Scene3DSurfaceMode;
  setScene3dSurfaceMode: (mode: Scene3DSurfaceMode) => void;
  /**
   * Which caves' walls the 3D scene draws while the walls are switched on: the selected cave's,
   * or those of every cave in view. Whether they are on at all stays in `overlayVisible`, under
   * the walls' own key, so the switch and the choice beside it are two settings of one layer.
   *
   * It starts on the selected cave, which is the mode that reads one mesh because somebody picked
   * a cave; the other reads a view's worth, and that is a thing to be asked for. Session state for
   * the same reason as the surface mode above.
   */
  scene3dWallsMode: SurveyWalls3DMode;
  setScene3dWallsMode: (mode: SurveyWalls3DMode) => void;
  /**
   * Whether the 3D scene draws the passages a survey's reading built at an estimated size, and in
   * which colour: as built, the same as the walls, or a chosen one. Shown, in their built colour,
   * until the viewer says otherwise. Session state for the same reason as the walls' mode.
   */
  scene3dEstimatedPassages: EstimatedPassagesDisplay;
  setScene3dEstimatedPassages: (display: EstimatedPassagesDisplay) => void;
  /**
   * The vertical exaggeration a saved view brought into this session, which the 3D scene is drawn
   * at in place of the person's own preference until they choose a factor themselves. Undefined
   * while no view has set one. Session state, so opening somebody's view does not change how this
   * browser draws the scene the next time it is opened.
   */
  scene3dExaggerationOfView: number | undefined;
  setScene3dExaggerationOfView: (factor: number | undefined) => void;
  /**
   * Whether the 3D scene's camera and the flat map's view move together. On by default: two views
   * showing different places is the surprising state, not the useful one.
   *
   * Uncoupled, the camera can be flown down a passage without dragging the map along behind it,
   * and the map can be taken off to a neighbouring valley without pulling the camera out of the
   * cave. Only the extent travels under this switch — a pick made in either view still lights up
   * in the other, because uncoupling the cameras is not asking to stop sharing what is selected.
   *
   * Session state rather than a stored preference, for the same reason as the surface mode above:
   * it belongs to the view being worked in, not to the browser. Somebody uncouples to look at one
   * thing for a few minutes; a scene that silently stopped following the map a fortnight ago
   * reads as a fault rather than as a setting.
   */
  scene3dCoupledToMap: boolean;
  setScene3dCoupledToMap: (coupled: boolean) => void;
  /**
   * Per-base-layer opacity (0..1), keyed by catalog id. Only the active base is visible
   * at a time, but each base remembers its own value so switching restores it. A missing
   * key means fully opaque.
   */
  baseOpacity: Record<number, number>;
  setBaseOpacity: (id: number, opacity: number) => void;
  /**
   * Replaces the whole base-opacity map at once — used when restoring a saved view, so a
   * base the view doesn't mention reverts to opaque instead of keeping an earlier manual
   * dim (a plain per-key merge would leave stale values in place).
   */
  resetBaseOpacity: (opacities: Record<number, number>) => void;
}

/**
 * The ceiling on how many objects can be picked at once until the installation's own has been
 * read — the server's default. Bulk actions write per object through the ordinary gates, so the
 * ceiling is what keeps one gesture from becoming hundreds of requests.
 */
export const DEFAULT_SELECTION_SET_MAX = 200;

/**
 * How far back the panel can go. Long enough to retrace an afternoon's clicking, short enough
 * that the list is never something a person scrolls.
 */
const MAX_SELECTION_HISTORY = 50;

function sameSelection(a: WorkspaceSelection | null, b: WorkspaceSelection | null): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}

/**
 * Whether the panel answers with the working set rather than the single selection.
 *
 * Several objects picked by hand need at least two to be a set; one picked by hand is simply the
 * selection. A list's whole result put on the map is a set at any size: a filter narrowed to one
 * row still has to reach the set's actions and its "save as a filter", or the result that was
 * handed over would silently vanish behind whatever was clicked last.
 */
export function showsWorkingSet(
  selectionSet: readonly SelectedRef[],
  source: SelectionSetSource | null,
): boolean {
  return selectionSet.length > 1 || (source !== null && selectionSet.length >= 1);
}

export const useWorkspaceStore = create<WorkspaceState>((set, get) => ({
  selection: null,
  setSelection: (selection) =>
    set((state) => {
      if (sameSelection(state.selection, selection)) {
        return { selection };
      }

      if (selection === null) {
        // Deselecting is not a place to come back to; the history keeps its shape so that
        // pressing Escape and then Back returns to what was selected before, not to nothing.
        return { selection };
      }

      // Selecting something after going back drops the forward tail, which is what every
      // back/forward anybody has used does.
      const trimmed = state.selectionHistory.slice(0, state.selectionCursor + 1);
      const next = [...trimmed, selection].slice(-MAX_SELECTION_HISTORY);
      return { selection, selectionHistory: next, selectionCursor: next.length - 1 };
    }),
  selectionSet: [],
  setSelectionSet: (refs) =>
    set((state) => ({ selectionSet: refs.slice(0, state.selectionSetMax), selectionSetSource: null })),
  selectionSetSource: null,
  setSelectionSetFromResult: (refs, source) =>
    set((state) => ({ selectionSet: refs.slice(0, state.selectionSetMax), selectionSetSource: source })),
  toggleInSelectionSet: (ref) =>
    set((state) => {
      const without = state.selectionSet.filter((x) => !(x.kind === ref.kind && x.id === ref.id));
      return {
        selectionSet:
          without.length === state.selectionSet.length
            ? [...state.selectionSet, ref].slice(0, state.selectionSetMax)
            : without,
        selectionSetSource: null,
      };
    }),
  clearSelectionSet: () => set({ selectionSet: [], selectionSetSource: null }),
  filterLayers: [],
  setFilterLayers: (next) =>
    set((state) => ({ filterLayers: typeof next === 'function' ? next(state.filterLayers) : next })),
  unreadableFilterLayers: [],
  setUnreadableFilterLayers: (ids) =>
    set((state) =>
      state.unreadableFilterLayers.join(',') === ids.join(',') ? {} : { unreadableFilterLayers: ids },
    ),
  selectionSetMax: DEFAULT_SELECTION_SET_MAX,
  setSelectionSetMax: (max) =>
    set((state) => {
      if (!Number.isInteger(max) || max < 1 || max === state.selectionSetMax) {
        return {};
      }
      return state.selectionSet.length > max
        ? { selectionSetMax: max, selectionSet: state.selectionSet.slice(0, max) }
        : { selectionSetMax: max };
    }),
  selectionHistory: [],
  selectionCursor: -1,
  goBackSelection: () =>
    set((state) => {
      const at = state.selectionCursor - 1;
      return at < 0
        ? {}
        : { selectionCursor: at, selection: state.selectionHistory[at] ?? null };
    }),
  goForwardSelection: () =>
    set((state) => {
      const at = state.selectionCursor + 1;
      return at >= state.selectionHistory.length
        ? {}
        : { selectionCursor: at, selection: state.selectionHistory[at] ?? null };
    }),
  canGoBackSelection: () => get().selectionCursor > 0,
  canGoForwardSelection: () => get().selectionCursor < get().selectionHistory.length - 1,
  visibleGeofileIds: [],
  setGeofileVisible: (id, visible) =>
    set((state) => ({
      visibleGeofileIds: visible
        ? [...new Set([...state.visibleGeofileIds, id])]
        : state.visibleGeofileIds.filter((x) => x !== id),
    })),
  visibleTileOverlayIds: [],
  setTileOverlayVisible: (id, visible) =>
    set((state) => ({
      visibleTileOverlayIds: visible
        ? [...new Set([...state.visibleTileOverlayIds, id])]
        : state.visibleTileOverlayIds.filter((x) => x !== id),
    })),
  tileOverlayOpacity: {},
  setTileOverlayOpacity: (id, opacity) =>
    set((state) => ({ tileOverlayOpacity: { ...state.tileOverlayOpacity, [id]: opacity } })),
  declutterLabels: true,
  setDeclutterLabels: (declutterLabels) => set({ declutterLabels }),
  visibleRasterIds: [],
  setRasterVisible: (id, visible) =>
    set((state) => ({
      visibleRasterIds: visible
        ? [...new Set([...state.visibleRasterIds, id])]
        : state.visibleRasterIds.filter((x) => x !== id),
    })),
  rasterOpacity: {},
  setRasterOpacity: (id, opacity) =>
    set((state) => ({ rasterOpacity: { ...state.rasterOpacity, [id]: opacity } })),
  visibleTerrainDerivativeIds: [],
  setTerrainDerivativeVisible: (id, visible) =>
    set((state) => ({
      visibleTerrainDerivativeIds: visible
        ? [...new Set([...state.visibleTerrainDerivativeIds, id])]
        : state.visibleTerrainDerivativeIds.filter((x) => x !== id),
    })),
  swapTerrainDerivative: (shownId, hiddenIds) =>
    set((state) => {
      const kept = state.visibleTerrainDerivativeIds.filter((id) => !hiddenIds.includes(id));
      if (shownId === null || kept.includes(shownId)) {
        return { visibleTerrainDerivativeIds: kept };
      }
      const replaced = state.visibleTerrainDerivativeIds.find((id) => hiddenIds.includes(id));
      return {
        visibleTerrainDerivativeIds: [...kept, shownId],
        ...(replaced === undefined
          ? {}
          : { overlayOpacity: { ...state.overlayOpacity, [shownId]: state.overlayOpacity[replaced] ?? 1 } }),
      };
    }),
  visibleCavePotentialIds: [],
  setCavePotentialVisible: (id, visible) =>
    set((state) => ({
      visibleCavePotentialIds: visible
        ? [...new Set([...state.visibleCavePotentialIds, id])]
        : state.visibleCavePotentialIds.filter((x) => x !== id),
    })),
  terrainFlowPictures: {},
  setTerrainFlowPicture: (id, product) =>
    set((state) => {
      const rest = { ...state.terrainFlowPictures };
      delete rest[id];
      return { terrainFlowPictures: product === null ? rest : { ...rest, [id]: product } };
    }),
  catchmentQuestion: null,
  askCatchment: (question) => set({ catchmentQuestion: question }),
  overlayOpacity: {},
  setOverlayOpacity: (key, opacity) =>
    set((state) => ({ overlayOpacity: { ...state.overlayOpacity, [key]: opacity } })),
  overlayVisible: {},
  setOverlayVisible: (key, visible) =>
    set((state) => ({ overlayVisible: { ...state.overlayVisible, [key]: visible } })),
  scene3dSurfaceMode: 'overlay',
  setScene3dSurfaceMode: (scene3dSurfaceMode) => set({ scene3dSurfaceMode }),
  scene3dWallsMode: 'selected',
  setScene3dWallsMode: (scene3dWallsMode) => set({ scene3dWallsMode }),
  scene3dEstimatedPassages: DEFAULT_ESTIMATED_PASSAGES_DISPLAY,
  setScene3dEstimatedPassages: (scene3dEstimatedPassages) => set({ scene3dEstimatedPassages }),
  scene3dExaggerationOfView: undefined,
  setScene3dExaggerationOfView: (scene3dExaggerationOfView) => set({ scene3dExaggerationOfView }),
  scene3dCoupledToMap: true,
  setScene3dCoupledToMap: (scene3dCoupledToMap) => set({ scene3dCoupledToMap }),
  baseOpacity: {},
  setBaseOpacity: (id, opacity) =>
    set((state) => ({ baseOpacity: { ...state.baseOpacity, [id]: opacity } })),
  resetBaseOpacity: (opacities) => set({ baseOpacity: opacities }),
}));
