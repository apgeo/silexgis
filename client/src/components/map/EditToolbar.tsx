// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';
import MeasureButton from '@terrestris/react-geo/dist/Button/MeasureButton/MeasureButton';
import {
  AimOutlined,
  BorderOutlined,
  CheckOutlined,
  CloseOutlined,
  ColumnWidthOutlined,
  DeleteOutlined,
  DragOutlined,
  EditOutlined,
  EnvironmentOutlined,
  LoginOutlined,
  MinusOutlined,
  RedoOutlined,
  ToolOutlined,
  UndoOutlined,
} from '@ant-design/icons';
import { App, Badge, Divider, Popconfirm, Segmented, Space, Tooltip } from 'antd';
import Button from '../Button.tsx';
import type Feature from 'ol/Feature';
import { useTranslation } from 'react-i18next';
import {
  createFeature,
  fetchFeature,
  updateFeature,
  useGenericFeatureTypes,
} from '../../api/hooks.ts';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import {
  MapEditController,
  type DrawShape,
  type EditMode,
  type EditState,
  type PlacementMode,
} from '../../map/mapEdit.ts';
import { coarsePointer } from '../../map/pointer.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import { surfaceFeaturesChanged } from '../../workspace/surfaceFeatureRefresh.ts';
import FeatureEditModal, { type FeatureAttributeValues } from '../features/FeatureEditModal.tsx';
import CaveAddModal from './CaveAddModal.tsx';
import { featureProblemMessage } from '../features/featureProblems.ts';
import FeaturePalette, { FeatureSymbol } from './FeaturePalette.tsx';
import { drawShapeForType, drawShapesForType } from './featureTypeGroups.ts';

interface EditToolbarProps {
  controller: MapEditController;
  /**
   * Whether the reshaping tools — modify and move — may take hold of a saved feature. False while
   * a feature this person may not change is selected, or until its own rights have answered: the
   * panel beside them is saying this one is not theirs to change. Features drawn here and not
   * saved yet can be reshaped regardless. The server refuses the save either way.
   */
  mayModify?: boolean;
  /**
   * The selected feature's own rights are still on their way. The reshaping tools are not offered
   * meanwhile, but one already armed is left armed: the tap that selected the feature may be the
   * one that just took hold of its vertex.
   */
  rightsPending?: boolean;
  /**
   * Laid out as on a phone — one scrolling strip of tools beside a pinned save cluster — in a
   * pane too narrow for the wrapping desktop row, which there ran to four rows over the map.
   */
  compact?: boolean;
}

/** Pinned shortcuts beyond this many stay reachable through the palette only. */
const MAX_PINNED_BUTTONS = 8;

/** Dispatches edit intents to the MapEditController; owns no OL objects itself. */
export default function EditToolbar({
  controller,
  mayModify = true,
  rightsPending = false,
  compact = false,
}: EditToolbarProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const phone = useIsMobile();
  const isMobile = phone || compact;
  // On a phone the bar waits behind one Edit button until somebody means to edit, and its tools
  // wait behind Tools: the strip of a dozen buttons used to cover the bottom of a small map that
  // most people open to read.
  const [phoneEditing, setPhoneEditing] = useState(false);
  const [phoneToolsOpen, setPhoneToolsOpen] = useState(false);
  const { data: featureTypes } = useGenericFeatureTypes();
  const [state, setState] = useState<EditState>({
    mode: 'none', snap: true, canUndo: false, canRedo: false, dirty: 0, created: 0, sketchActive: false,
  });
  const [typeId, setTypeId] = useState<number>();
  // Which shape a many-shaped type is being drawn as, until another one is picked.
  const [chosenShape, setChosenShape] = useState<DrawShape>();
  const [saving, setSaving] = useState(false);
  // Measuring lives outside the edit controller (react-geo owns those
  // interactions); arming either side disarms the other.
  const [measure, setMeasure] = useState<'line' | 'polygon' | null>(null);
  // Freshly drawn feature awaiting attributes; the modal stashes them on the
  // OL feature (pendingAttrs) — nothing hits the server until Save.
  const [pendingFeature, setPendingFeature] = useState<Feature | null>(null);
  // A landed cave/entrance placement click awaiting its create dialog.
  const [placement, setPlacement] = useState<{ mode: PlacementMode; lonLat: [number, number] } | null>(null);

  useEffect(
    () =>
      controller.subscribe((s) => {
        setState(s);
        // The context menu can arm drawing directly on the controller; follow its
        // armed type so the palette trigger and shape stay truthful.
        setTypeId((prev) => (s.mode === 'draw' && s.drawTypeId !== undefined ? s.drawTypeId : prev));
      }),
    [controller],
  );

  // The reshaping tools are offered while there is something they may take hold of: a saved
  // feature this person may change, or one drawn here and not saved yet.
  const reshapeOffered = mayModify || state.created > 0;

  // Nothing left the tools may take hold of while one was armed (a feature this person may not
  // change was selected, say): the tool is put down rather than left working on it.
  useEffect(() => {
    if (!reshapeOffered && !rightsPending && (state.mode === 'modify' || state.mode === 'translate')) {
      controller.setMode('none');
    }
  }, [reshapeOffered, rightsPending, state.mode, controller]);

  useEffect(() => {
    controller.onDrawEnd = (feature) => setPendingFeature(feature);
    controller.onPointPlaced = (mode, lonLat) => setPlacement({ mode, lonLat });
    return () => {
      controller.onDrawEnd = undefined;
      controller.onPointPlaced = undefined;
    };
  }, [controller]);

  const pinnedTypeIds = useUiPrefsStore((s) => s.pinnedTypeIds);
  const pinnedTypes = pinnedTypeIds
    .map((id) => featureTypes?.find((ft) => Number(ft.id) === id))
    .filter((ft) => ft !== undefined)
    .slice(0, MAX_PINNED_BUTTONS);

  const selectedType = featureTypes?.find((ft) => Number(ft.id) === typeId);

  // A type accepting several shapes — a doline is a marker on a small one and a drawn outline on a
  // large one — is armed with whichever the person last chose for it, and offers the choice. Left
  // to a default it would always arm as the first, and the shape the type accepts as well could
  // never be drawn at all.
  const shapeChoices = drawShapesForType(selectedType);
  const fixedShape =
    drawShapeForType(selectedType) ??
    (chosenShape && shapeChoices.includes(chosenShape) ? chosenShape : shapeChoices[0]);

  // Picking a symbol (palette or pinned shortcut) arms drawing immediately
  // (reference-software behavior), with the shape implied by the type's
  // accepted geometry classes.
  const armType = (id: number) => {
    setTypeId(id);
    setMeasure(null);
    const picked = featureTypes?.find((ft) => Number(ft.id) === id);
    const shapes = drawShapesForType(picked);
    // Picking a symbol clears any earlier shape choice: the shapes a type offers are its own, so
    // carrying "polygon" over to a marker-only type would arm the tool with a shape that type
    // cannot hold.
    const shape = drawShapeForType(picked) ?? shapes[0];
    setChosenShape(shapes.length > 1 ? shape : undefined);
    controller.setMode('draw', shape, id);
  };

  const setMode = (mode: EditMode, shape?: DrawShape) => {
    setMeasure(null);
    controller.setMode(state.mode === mode && mode !== 'draw' ? 'none' : mode, shape, typeId);
  };

  // The controller's mode change is announced to MapPage, which sets its own state. It has to run
  // here in the handler: inside a state updater it would run whenever React computes the update,
  // which can be during this component's render, and React refuses a parent's update from there.
  const toggleMeasure = (type: 'line' | 'polygon') => {
    const next = measure === type ? null : type;
    if (next) {
      controller.setMode('none');
    }
    setMeasure(next);
  };

  // Each entry is sent on its own and taken off the pending list the moment the server accepts it,
  // so a save that fails part way leaves only what was not saved, and pressing Save again sends
  // only that — never a second copy of a feature that was already created. One refusal does not
  // stop the rest: each entry stands alone, so whatever the server would accept is saved in one
  // press rather than one entry per attempt.
  const save = async () => {
    setSaving(true);
    let saved = 0;
    let failed = 0;
    // The first refusal is the one reported: one sentence the editor can act on, rather than a
    // list of every failure, which in a batch of identical drawings is usually the same rule.
    let firstReason: string | undefined;
    // Each refused entry is also marked on the map: in a batch of look-alike drawings the
    // sentence alone does not say which one to correct.
    const refused = (reason: string, mark: () => void) => {
      failed += 1;
      firstReason ??= reason;
      mark();
    };
    try {
      controller.clearRefused();
      const { created, modified } = controller.getPendingEdits();
      for (const { feature } of created) {
        const attrs = feature.get('pendingAttrs') as FeatureAttributeValues | undefined;
        const featureTypeId = attrs?.featureTypeId ?? Number(feature.get('featureTypeId') ?? typeId ?? 0);
        if (!featureTypeId) {
          // Nothing names a type for this drawing; sending it would only earn the same refusal.
          refused(t('mapEdit.problems.typeRequired'), () => controller.markCreatedRefused(feature));
          continue;
        }
        try {
          const answer = await createFeature({
            kind: 'generic',
            name: attrs?.name ?? null,
            featureTypeId,
            geometry: MapEditController.toGeoJsonGeometry(feature.getGeometry()!) as never,
            description: attrs?.description ?? null,
            properties: (attrs?.properties ?? null) as never,
            parents: attrs?.primaryParentId
              ? [{ parentId: attrs.primaryParentId, isPrimary: true }]
              : null,
            locationProtected: attrs?.locationProtected ?? false,
            cavingGroupId: null,
            visibility: attrs?.visibility ?? 'private',
          });
          controller.markCreatedSaved(feature, answer.id);
          saved += 1;
        } catch (error) {
          refused(featureProblemMessage(error, t), () => controller.markCreatedRefused(feature));
        }
      }
      for (const [id, geometry] of modified) {
        const markRefused = () => controller.markModifiedRefused(id);
        try {
          // The version the reshaping began from, not the one the read below finds: that read is
          // made now, and a change somebody else saved since the editor took hold of the shape
          // would pass a check against it and be overwritten. A refusal leaves the shape pending,
          // and pressing Save again is refused again — the way on is to discard and reshape the
          // newer one. Only when that version could not be read does the save carry the newest
          // one read.
          const ifMatch = await controller.openedVersion(id);
          const { feature: current } = await fetchFeature(id);
          // The detail DTO carries the type as its code; the update contract wants the id. A type
          // that cannot be found in the catalogue is not guessed: an update is a full replacement,
          // so a made-up id would either be refused or move the feature to another type.
          const currentTypeId = featureTypes?.find((ft) => ft.code === current.featureTypeCode)?.id;
          if (currentTypeId === undefined) {
            refused(t('mapEdit.typeUnresolved'), markRefused);
            continue;
          }
          await updateFeature(id, {
            name: current.name,
            featureTypeId: Number(currentTypeId),
            geometry: geometry as never,
            description: current.description,
            properties: current.properties,
            locationProtected: current.locationProtected,
            cavingGroupId: current.cavingGroupId,
            visibility: current.visibility,
          }, ifMatch);
          controller.markModifiedSaved(id, geometry);
          saved += 1;
        } catch (error) {
          refused(featureProblemMessage(error, t), markRefused);
        }
      }
      if (failed === 0) {
        controller.reset();
        message.success(t('common.saved'));
      } else {
        // What was saved is already off the pending list; the rest stays on the map, pending —
        // the layer keeps unsaved edits through a reload — for the editor to correct and save again.
        message.error(t('mapEdit.saveIncomplete', { saved, failed, reason: firstReason }));
      }
      if (saved > 0) {
        surfaceFeaturesChanged();
      }
    } finally {
      setSaving(false);
    }
  };

  const discard = () => {
    controller.reset();
    surfaceFeaturesChanged();
  };

  const pendingGeometryType = (pendingFeature?.getGeometry()?.getType() ?? 'Point') as DrawShape;

  const deleteVertex = () => {
    // Modify deletes the vertex the pointer last touched; with nothing touched yet the
    // button would look broken, so say what the gesture is instead. Keyed so that
    // tapping it repeatedly replaces the hint rather than stacking copies of it.
    if (!controller.removeVertex()) {
      message.info({ content: t('mapEdit.deleteVertexHint'), key: 'sketch-hint' });
    }
  };

  const finishDrawing = () => {
    // Refused while the shape is too small to be valid — which is the one case where
    // the button genuinely cannot do anything, so it has to say why.
    if (!controller.finishDrawing()) {
      message.info({ content: t('mapEdit.finishDrawingHint'), key: 'sketch-hint' });
    }
  };

  // Finishing a shape by gesture means hitting its last vertex, or double-tapping — which
  // the map reads as a zoom. Everything multi-vertex therefore gets explicit buttons on a
  // touch device. Measuring is react-geo's own interaction, so its sketch is not in
  // EditState; the armed measure tool is the honest stand-in for "a measurement is being
  // drawn", and the controller's finish/abort reach that Draw the same way.
  const touch = coarsePointer();
  const multiVertexDraw = state.drawShape === 'LineString' || state.drawShape === 'Polygon';
  const sketching = (state.sketchActive && multiVertexDraw) || measure !== null;
  const sketchBar = touch && (sketching || state.mode === 'modify') && (
    <div className="map-sketch-bar" data-testid="map-sketch-bar">
      {sketching ? (
        <Space size={8}>
          <Button icon={<MinusOutlined />} data-testid="sketch-remove-point" onClick={() => controller.removeLastPoint()}>
            {t('mapEdit.removeLastPoint')}
          </Button>
          <Button type="primary" icon={<CheckOutlined />} data-testid="sketch-finish" onClick={finishDrawing}>
            {t('mapEdit.finishDrawing')}
          </Button>
          <Button icon={<CloseOutlined />} data-testid="sketch-cancel" onClick={() => controller.abortDrawing()}>
            {t('common.cancel')}
          </Button>
        </Space>
      ) : (
        <Button icon={<DeleteOutlined />} data-testid="sketch-delete-vertex" onClick={deleteVertex}>
          {t('mapEdit.deleteVertex')}
        </Button>
      )}
    </div>
  );

  // A placing tool waits for one click anywhere on the map, so while it is armed the map says so
  // and offers the way out; the pressed button alone is easy to forget about.
  const placing = state.mode === 'add-cave' || state.mode === 'add-entrance';
  const placingBar = placing && (
    <div className="map-placing-bar" data-testid="map-placing-bar" role="status">
      <Space size={8} wrap>
        <span>
          {t(state.mode === 'add-cave' ? 'mapEdit.placingCave' : 'mapEdit.placingEntrance')}
          {!touch && <> {t('mapEdit.placingEscape')}</>}
        </span>
        <Button size="small" icon={<CloseOutlined />} onClick={() => controller.setMode('none')}>
          {t('common.cancel')}
        </Button>
      </Space>
    </div>
  );

  const toolStrip = (
    <Space size={4} wrap={!isMobile}>
      <FeaturePalette featureTypes={featureTypes ?? []} value={typeId} onChange={armType} />
      {pinnedTypes.map((ft) => {
        const id = Number(ft.id);
        return (
          <Tooltip key={id} title={ft.name}>
            <Button
              size="small"
              type={state.mode === 'draw' && typeId === id ? 'primary' : 'default'}
              icon={<FeatureSymbol type={ft} size={16} />}
              aria-label={ft.name}
              data-testid={`pinned-type-${id}`}
              onClick={() => armType(id)}
            />
          </Tooltip>
        );
      })}
      <Tooltip title={t('mapEdit.draw')}>
        <Button
          size="small"
          type={state.mode === 'draw' ? 'primary' : 'default'}
          icon={<EditOutlined />}
          aria-label={t('mapEdit.draw')}
          aria-pressed={state.mode === 'draw'}
          disabled={typeId === undefined}
          onClick={() => setMode('draw', fixedShape)}
        />
      </Tooltip>
      {shapeChoices.length > 1 && (
        <span data-testid="draw-shape-choice">
          <Segmented
            size="small"
            value={fixedShape}
            options={shapeChoices.map((shape) => ({
              value: shape,
              label: t(`mapEdit.shapes.${shape}`),
            }))}
            onChange={(value) => {
              const shape = value as DrawShape;
              setChosenShape(shape);
              controller.setMode('draw', shape, typeId);
            }}
          />
        </span>
      )}
      <Tooltip title={reshapeOffered ? t('mapEdit.modify') : t('mapEdit.selectionNotEditable')}>
        <Button
          size="small"
          type={state.mode === 'modify' ? 'primary' : 'default'}
          icon={<AimOutlined />}
          aria-label={t('mapEdit.modify')}
          aria-pressed={state.mode === 'modify'}
          disabled={!reshapeOffered}
          onClick={() => setMode('modify')}
        />
      </Tooltip>
      <Tooltip title={reshapeOffered ? t('mapEdit.translate') : t('mapEdit.selectionNotEditable')}>
        <Button
          size="small"
          type={state.mode === 'translate' ? 'primary' : 'default'}
          icon={<DragOutlined />}
          aria-label={t('mapEdit.translate')}
          aria-pressed={state.mode === 'translate'}
          disabled={!reshapeOffered}
          onClick={() => setMode('translate')}
        />
      </Tooltip>
      <Tooltip title={t('mapEdit.snap')}>
        <Button
          size="small"
          type={state.snap ? 'primary' : 'default'}
          ghost={state.snap}
          aria-pressed={state.snap}
          onClick={() => controller.toggleSnap()}
        >
          {t('mapEdit.snapShort')}
        </Button>
      </Tooltip>
      <Divider orientation="vertical" />
      <Tooltip title={t('mapEdit.newCaveHere')}>
        <Button
          size="small"
          type={state.mode === 'add-cave' ? 'primary' : 'default'}
          icon={<EnvironmentOutlined />}
          aria-label={t('mapEdit.newCaveHere')}
          aria-pressed={state.mode === 'add-cave'}
          onClick={() => setMode('add-cave')}
          data-testid="tool-add-cave"
        />
      </Tooltip>
      <Tooltip title={t('mapEdit.newEntranceHere')}>
        <Button
          size="small"
          type={state.mode === 'add-entrance' ? 'primary' : 'default'}
          icon={<LoginOutlined />}
          aria-label={t('mapEdit.newEntranceHere')}
          aria-pressed={state.mode === 'add-entrance'}
          onClick={() => setMode('add-entrance')}
          data-testid="tool-add-entrance"
        />
      </Tooltip>
      <Divider orientation="vertical" />
      <Tooltip title={t('mapEdit.undo')}>
        <Button
          size="small"
          icon={<UndoOutlined />}
          aria-label={t('mapEdit.undo')}
          disabled={!state.canUndo}
          onClick={() => controller.undo()}
        />
      </Tooltip>
      <Tooltip title={t('mapEdit.redo')}>
        <Button
          size="small"
          icon={<RedoOutlined />}
          aria-label={t('mapEdit.redo')}
          disabled={!state.canRedo}
          onClick={() => controller.redo()}
        />
      </Tooltip>
      <Divider orientation="vertical" />
      <MeasureButton
        size="small"
        measureType="line"
        pressed={measure === 'line'}
        onChange={() => toggleMeasure('line')}
        tooltip={t('mapEdit.measureDistance')}
        aria-label={t('mapEdit.measureDistance')}
        icon={<ColumnWidthOutlined />}
        pressedIcon={<ColumnWidthOutlined />}
        showSegmentLengths
        clickToDrawText={t('mapEdit.clickToMeasure')}
        continueLineMsg={t('mapEdit.continueLine')}
      />
      <MeasureButton
        size="small"
        measureType="polygon"
        pressed={measure === 'polygon'}
        onChange={() => toggleMeasure('polygon')}
        tooltip={t('mapEdit.measureArea')}
        aria-label={t('mapEdit.measureArea')}
        icon={<BorderOutlined />}
        pressedIcon={<BorderOutlined />}
        clickToDrawText={t('mapEdit.clickToMeasure')}
        continuePolygonMsg={t('mapEdit.continueArea')}
      />
    </Space>
  );

  const saveCluster = (
    <Space size={4}>
      <Badge count={state.dirty} size="small">
        <Button
          size="small"
          type="primary"
          icon={<CheckOutlined />}
          disabled={state.dirty === 0}
          loading={saving}
          onClick={() => void save()}
        >
          {t('common.save')}
        </Button>
      </Badge>
      {/* Asks first: nothing brings a discarded drawing back, and on a phone this button sits
          right beside Save. */}
      <Popconfirm
        title={t('mapEdit.discardConfirm', { count: state.dirty })}
        okText={t('mapEdit.discardConfirmOk')}
        okButtonProps={{ danger: true }}
        onConfirm={discard}
        disabled={state.dirty === 0}
      >
        <Tooltip title={t('mapEdit.discard')}>
          <Button
            size="small"
            icon={<CloseOutlined />}
            aria-label={t('mapEdit.discard')}
            disabled={state.dirty === 0}
          />
        </Tooltip>
      </Popconfirm>
    </Space>
  );

  /*
    Both dialogs are mounted only once there is something for them to be about, rather than
    kept mounted and closed.

    Each of them makes a form store on its first render and hands it to a `Form` that lives
    inside the dialog — which is not rendered while the dialog is shut. Mounted-but-closed,
    the store therefore exists with nothing attached to it: anything set on it goes nowhere,
    and the effect that clears one dialog's fields on close spends every render clearing a
    store no field belongs to. Mounting with the work means the store is made when the fields
    are, and thrown away with them, so no such gap exists. What it costs is the closing
    animation on these two: they leave the screen at once instead of fading.
  */
  const dialogs = (
    <>
      {placement && (
        <CaveAddModal
          mode={placement.mode}
          lonLat={placement.lonLat}
          onClose={() => setPlacement(null)}
        />
      )}
      {pendingFeature !== null && (
        <FeatureEditModal
          open
          title={t('features.newFeature')}
          geometryType={pendingGeometryType}
          withParent
          initial={{
            featureTypeId: Number(pendingFeature.get('featureTypeId') ?? typeId),
            visibility: 'private',
          }}
          onCancel={() => setPendingFeature(null)}
          onSubmit={(values) => {
            // Stash on the OL feature; the type also drives the map symbol.
            pendingFeature.set('pendingAttrs', values);
            pendingFeature.set('featureTypeId', values.featureTypeId);
            setPendingFeature(null);
          }}
        />
      )}
    </>
  );

  // On a phone: Edit first. Once editing — or whenever something is armed or waiting to be saved,
  // however it started (a long-press on the map places a point without the bar) — Save and
  // Discard are pinned in sight and every other tool is one press away behind Tools, in the same
  // scrolling strip a narrow pane uses. Done puts the bar away, once nothing waits to be saved.
  if (phone && !compact) {
    const engaged =
      phoneEditing || state.dirty > 0 || state.mode !== 'none' || state.sketchActive || measure !== null;
    if (!engaged) {
      return (
        <>
          {placingBar}
          {sketchBar}
          <div className="map-edit-toolbar map-edit-toolbar-mobile">
            <Button size="small" icon={<EditOutlined />} onClick={() => setPhoneEditing(true)} data-testid="edit-start">
              {t('mapEdit.phoneStart')}
            </Button>
            {dialogs}
          </div>
        </>
      );
    }
    return (
      <>
        {placingBar}
        {sketchBar}
        <div className="map-edit-toolbar map-edit-toolbar-mobile map-edit-toolbar-phone">
          {phoneToolsOpen && (
            <div className="map-edit-tools" data-testid="edit-tool-strip">
              {toolStrip}
            </div>
          )}
          <div className="map-edit-phone-row">
            <Button
              size="small"
              icon={<ToolOutlined />}
              aria-expanded={phoneToolsOpen}
              onClick={() => setPhoneToolsOpen((was) => !was)}
              data-testid="edit-tools"
            >
              {t('mapEdit.phoneTools')}
            </Button>
            <div className="map-edit-save" data-testid="edit-save-cluster">
              {saveCluster}
            </div>
            <Button
              size="small"
              disabled={state.dirty > 0}
              onClick={() => {
                controller.setMode('none');
                setMeasure(null);
                setPhoneToolsOpen(false);
                setPhoneEditing(false);
              }}
              data-testid="edit-done"
            >
              {t('mapEdit.phoneDone')}
            </Button>
          </div>
          {dialogs}
        </div>
      </>
    );
  }

  // In a pane as narrow as a phone every tool stays reachable by scrolling the strip sideways,
  // but the save cluster is pinned outside it: unsaved edits must never be the thing that
  // scrolled off.
  if (isMobile) {
    return (
      <>
        {placingBar}
        {sketchBar}
        <div className="map-edit-toolbar map-edit-toolbar-mobile">
          <div className="map-edit-tools" data-testid="edit-tool-strip">
            {toolStrip}
          </div>
          <div className="map-edit-save" data-testid="edit-save-cluster">
            {saveCluster}
          </div>
          {dialogs}
        </div>
      </>
    );
  }

  return (
    <>
      {placingBar}
      {sketchBar}
      <div className="map-edit-toolbar">
        {toolStrip}
        <Divider orientation="vertical" />
        {saveCluster}
        {dialogs}
      </div>
    </>
  );
}
