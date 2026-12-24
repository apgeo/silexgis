// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useRef, useState } from 'react';
import { AimOutlined, DeleteOutlined, EditOutlined, ExportOutlined } from '@ant-design/icons';
import {
  Alert, App, ConfigProvider, Descriptions, Empty, Flex, Popconfirm, Spin, Tag, Typography,
} from 'antd';
import Button from '../Button.tsx';
import ShowAsGraphButton from '../graph/ShowAsGraphButton.tsx';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import {
  useCave,
  useCaveSummary,
  useCaveTypes,
  useClusterEntrances,
  useDeleteFeature,
  useEntrances,
  useFeature,
  useFeatureTypes,
  useTripLog,
  useTripTypes,
  useUpdateFeature,
} from '../../api/hooks.ts';
import { isConcurrencyConflict } from '../../api/client.ts';
import { versionReadWith } from '../../api/readingVersion.ts';
import { useFeatureRights } from '../../api/hooks/objectRights.ts';
import { useCoordinateFormatter } from '../../hooks/useCoordinateFormat.ts';
import OtherFormats from '../coordinates/OtherFormats.tsx';
import { mapFilterParams } from '../../map/mapFilters.ts';
import { entranceSelection } from '../../map/selectionUrl.ts';
import { surfaceFeaturesChanged } from '../../workspace/surfaceFeatureRefresh.ts';
import { viewFitGeometry, viewFlyTo } from '../../workspace/viewCamera.ts';
import {
  showsWorkingSet,
  useWorkspaceStore,
  type CaveSelection,
  type ClusterSelection,
  type EntranceSelection,
  type FeatureSelection,
  type TripSelection,
} from '../../stores/workspaceStore.ts';
import { type HistoryRestore } from '../history/HistoryPanel.tsx';
import FeatureEditModal, { type FeatureAttributeValues } from '../features/FeatureEditModal.tsx';
import { featureProblemMessage } from '../features/featureProblems.ts';
import TripStateTag from '../trips/TripStateTag.tsx';
import { tripTypeLabelOf } from '../trips/tripTypes.ts';
import MultiSelectionCard from './MultiSelectionCard.tsx';
import ReadFailedAlert from '../ReadFailedAlert.tsx';
import PanelDock from './PanelDock.tsx';
import SelectionSections, { PanelSectionsMenu } from './SelectionSections.tsx';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import type { PanelScope } from '../../stores/panelPrefs.ts';
import { parsePropertiesSchema } from '../typedProperties/propertiesSchema.ts';
import { typedFieldLabel, typedValueText } from '../geology/lithology.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';
import { CoordinateStack, CoordinateText } from '../coordinates/CoordinateText.tsx';

/**
 * The panel beside the map: what is selected, in the sections this person arranged.
 *
 * `scope` is which panel this is. Each keeps its own arrangement — the main dock, the 3D dock and
 * every pop-out window — because a window somebody opened to watch one thing should not be
 * rearranged by the window they work in.
 */
export default function SelectionPanel({
  scope = 'main',
  inScene = false,
}: {
  scope?: PanelScope;
  /** Mounted beside the 3D scene rather than the map: the empty panel then points at the scene. */
  inScene?: boolean;
} = {}) {
  const { t } = useTranslation();
  const selection = useWorkspaceStore((s) => s.selection);
  const selectionSet = useWorkspaceStore((s) => s.selectionSet);
  const selectionSetSource = useWorkspaceStore((s) => s.selectionSetSource);
  const density = useUiPrefsStore((s) => s.panels[scope]?.density);

  const body = (() => {
    // Several things picked at once answers first: showing one of them and ignoring the rest is
    // what made a multi-selection look like it had not worked.
    if (showsWorkingSet(selectionSet, selectionSetSource)) {
      return <MultiSelectionCard />;
    }

    if (!selection) {
      return (
        <Flex align="center" justify="center" style={{ height: '100%', padding: 16 }}>
          <Empty
            description={t(inScene ? 'map.noSelectionInScene' : 'map.noSelection')}
            image={Empty.PRESENTED_IMAGE_SIMPLE}
          />
        </Flex>
      );
    }

    if (selection.kind === 'feature') {
      return <FeatureCard selection={selection} scope={scope} />;
    }

    if (selection.kind === 'cluster') {
      return <ClusterCard selection={selection} />;
    }

    // Named before the fall-through rather than left to it: the last arm reads a cave id off the
    // selection, and a kind that carries none would render an empty cave card instead of failing.
    if (selection.kind === 'trip') {
      return <TripCard selection={selection} />;
    }

    return <CaveCard selection={selection} scope={scope} />;
  })();

  // Density is a preference rather than a breakpoint, so it is applied where the panel is drawn
  // instead of being read by every component inside it.
  return (
    <ConfigProvider componentSize={density === 'compact' ? 'small' : undefined}>
      <Flex vertical style={{ height: '100%' }}>
        <PanelDock scope={scope} />
        <div style={{ flex: 1, minHeight: 0, overflow: 'auto' }}>{body}</div>
      </Flex>
    </ConfigProvider>
  );
}

/**
 * What a card draws when its own read failed and it holds nothing. Only the pending read spins: a
 * read that failed would otherwise leave the dock spinning for good. A settled refusal is the
 * server saying the thing is gone or not this reader's, which is worded as such and not retried.
 */
function SelectionReadFailed({
  error,
  onRetry,
  title,
  testId,
}: {
  error: unknown;
  onRetry: () => unknown;
  title: string;
  testId: string;
}) {
  const { t } = useTranslation();
  return (
    <div style={{ padding: 12 }}>
      <ReadFailedAlert
        isError
        error={error}
        held={false}
        onRetry={onRetry}
        title={title}
        refusedTitle={t('map.selectionRefused')}
        testId={testId}
      />
    </div>
  );
}

/** A clicked low-zoom cluster: list its member entrances without moving the camera. */
function ClusterCard({ selection }: { selection: ClusterSelection }) {
  const { t } = useTranslation();
  const setSelection = useWorkspaceStore((s) => s.setSelection);
  // A filter layer's cluster lists that filter's members; the main layer's, the map filter's.
  const { data, isPending, isError, error, refetch } = useClusterEntrances(
    selection.cell,
    selection.savedFilterId ? { savedFilterId: selection.savedFilterId } : mapFilterParams(),
  );

  const entrances = useMemo(() => {
    return (data?.features ?? [])
      .map((feature) => {
        const props = feature.properties as Record<string, unknown>;
        const coords = (feature.geometry as { coordinates?: number[] }).coordinates ?? [];
        return {
          id: String(props.id ?? ''),
          caveId: typeof props.caveId === 'string' ? props.caveId : null,
          name: typeof props.name === 'string' && props.name ? props.name : null,
          approximate: props.approximate === true,
          lon: Number(coords[0]),
          lat: Number(coords[1]),
        };
      })
      .filter((e) => e.id)
      .sort((a, b) => (a.name ?? '').localeCompare(b.name ?? ''));
  }, [data]);

  if (isPending) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin />
      </Flex>
    );
  }

  // A failed read is not a cluster of nobody: "0 entrances in this area" would be a claim about
  // the ground the server never made.
  if (isError && !data) {
    return (
      <SelectionReadFailed
        error={error}
        onRetry={refetch}
        title={t('map.clusterLoadFailed')}
        testId="cluster-load-failed"
      />
    );
  }

  return (
    <div style={{ padding: 12 }}>
      <Typography.Title level={5} style={{ marginTop: 0 }}>
        {t('map.clusterTitle', { count: entrances.length })}
      </Typography.Title>
      <Button
        icon={<AimOutlined />}
        size="small"
        style={{ marginBottom: 8 }}
        onClick={() => viewFlyTo(selection.lon, selection.lat, selection.zoom + 2)}
      >
        {t('map.zoomHere')}
      </Button>
      <Flex vertical gap={2}>
        {entrances.map((entrance) => (
          <Button
            key={entrance.id}
            type="text"
            size="small"
            style={{ justifyContent: 'flex-start' }}
            onClick={() => {
              setSelection(entranceSelection(entrance.id, entrance.caveId));
              viewFlyTo(entrance.lon, entrance.lat, 15);
            }}
          >
            {entrance.name ?? t('features.unnamed')}
            {entrance.approximate && (
              <Tag color="orange" style={{ marginLeft: 6 }}>
                {t('map.approximateShort')}
              </Tag>
            )}
          </Button>
        ))}
      </Flex>
    </div>
  );
}

/**
 * A trip picked off the map layer. Deliberately short: this is the panel beside a map, and what a
 * reader wants of a dot they just clicked is which day it was, what kind of trip, and a way
 * through to the account itself — not the account rendered in a column two hundred pixels wide.
 *
 * The way through is the router rather than a link that reloads the page, so the map, its layers
 * and everything already fetched survive the trip to the trip.
 */
function TripCard({ selection }: { selection: TripSelection }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { data: trip, isPending, isError, error, refetch } = useTripLog(selection.tripId);
  const { data: tripTypes } = useTripTypes();

  if (isError && !trip) {
    return (
      <SelectionReadFailed
        error={error}
        onRetry={refetch}
        title={t('map.selectionLoadFailed')}
        testId="trip-selection-load-failed"
      />
    );
  }

  if (isPending || !trip) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin />
      </Flex>
    );
  }

  const typeName = tripTypeLabelOf(trip.tripTypeId, tripTypes, t);
  // An end day is written down only when the trip ran over more than one, so an absent one is not
  // a gap in the record and must not be drawn as a range ending nowhere.
  const days = trip.tripDateEnd && trip.tripDateEnd !== trip.tripDate
    ? `${trip.tripDate} – ${trip.tripDateEnd}`
    : trip.tripDate;

  return (
    <div style={{ padding: 12 }} data-testid="trip-selection-card">
      <Typography.Title level={5} style={{ marginTop: 0 }}>
        {trip.title}
      </Typography.Title>
      <Descriptions size="small" column={1} items={[
        { key: 'date', label: t('trips.date'), children: days },
        ...(typeName ? [{ key: 'type', label: t('trips.type'), children: typeName }] : []),
        { key: 'state', label: t('trips.state'), children: <TripStateTag state={trip.state} /> },
      ]}
      />
      <Button
        type="primary"
        size="small"
        icon={<ExportOutlined />}
        style={{ marginTop: 12 }}
        onClick={() => navigate(`/trip-logs/${selection.tripId}`)}
        data-testid="trip-selection-open"
      >
        {t('trips.openTrip')}
      </Button>
    </div>
  );
}

function CaveCard({
  selection,
  scope,
}: {
  selection: EntranceSelection | CaveSelection;
  scope: PanelScope;
}) {
  const { t, i18n } = useTranslation();
  // Lengths and depths in the page's language, as the map's scale beside them is written: a Romanian
  // page that groups thousands with a dot cannot also use the dot as the decimal point.
  const measure = (value: number) => formatFigure(value, i18n.language, 2);
  const formatPosition = useCoordinateFormatter();
  const navigate = useNavigate();
  const { data: cave, isPending, isError, error, refetch } = useCave(selection.caveId);
  const { data: entrances } = useEntrances(selection.caveId);
  const { data: caveTypes } = useCaveTypes();
  // Shares its cache entry with the cave page, so moving between the two costs nothing.
  const { data: summary } = useCaveSummary(selection.caveId);

  if (isError && !cave) {
    return (
      <SelectionReadFailed
        error={error}
        onRetry={refetch}
        title={t('map.selectionLoadFailed')}
        testId="cave-selection-load-failed"
      />
    );
  }

  if (isPending || !cave) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin />
      </Flex>
    );
  }

  const entrance = selection.kind === 'entrance' ? entrances?.find((e) => e.id === selection.entranceId) : undefined;
  const typeName = caveTypes?.find((x) => x.id === cave.caveTypeId)?.name;

  const details = (
    <>
      {/* The headline picture, when the cave has one this reader may see. A cave is a place, and
          a photograph of the entrance says more about which place than any row of measurements —
          so it goes above them rather than under a section somebody has to open. */}
      {summary?.headlinePicture && (
        <img
          src={summary.headlinePicture.thumbnailUrl}
          alt={summary.headlinePicture.caption ?? cave.name ?? ''}
          loading="lazy"
          style={{
            width: '100%',
            maxHeight: 160,
            objectFit: 'cover',
            borderRadius: 6,
            marginBottom: 12,
            display: 'block',
          }}
        />
      )}
      {cave.approximateLocation && (
        <Alert type="warning" showIcon title={t('map.approximate')} style={{ marginBottom: 12 }} />
      )}
      <Descriptions column={1} size="small">
        {typeName && <Descriptions.Item label={t('caves.type')}>{typeName}</Descriptions.Item>}
        {cave.region && <Descriptions.Item label={t('caves.region')}>{cave.region}</Descriptions.Item>}
        {cave.surveyedLength != null && (
          <Descriptions.Item label={t('caves.surveyedLength')}>{measure(cave.surveyedLength)}</Descriptions.Item>
        )}
        {cave.depth != null && <Descriptions.Item label={t('caves.depth')}>{measure(cave.depth)}</Descriptions.Item>}
        <Descriptions.Item label={t('caves.entrances')}>{cave.entranceCount}</Descriptions.Item>
        {entrance && (
          <Descriptions.Item label={t('entrances.coordinates')}>
            <CoordinateStack>
              <CoordinateText>
                {formatPosition(
                  entrance.geom.coordinates[0],
                  entrance.geom.coordinates[1],
                  entrance.approximateLocation ? 'approximate' : undefined,
                )}
              </CoordinateText>
              <OtherFormats
                lon={entrance.geom.coordinates[0]}
                lat={entrance.geom.coordinates[1]}
                approximate={entrance.approximateLocation}
              />
            </CoordinateStack>
          </Descriptions.Item>
        )}
        <Descriptions.Item label={t('caves.visibility')}>
          <Tag>{t(`caves.visibilityValues.${cave.visibility}`)}</Tag>
        </Descriptions.Item>
      </Descriptions>
      <Flex gap={8} style={{ marginTop: 12 }}>
        <Button
          icon={<ExportOutlined />}
          onClick={() => navigate(`/caves/${cave.id}`)}
          type="primary"
          size="small"
        >
          {t('map.openCave')}
        </Button>
        <ShowAsGraphButton type="feature" id={cave.id} buttonType="default" />
        {entrance && (
          <Button
            icon={<AimOutlined />}
            size="small"
            onClick={() => viewFlyTo(entrance.geom.coordinates[0], entrance.geom.coordinates[1], 16)}
          >
            {t('map.zoomTo')}
          </Button>
        )}
      </Flex>
    </>
  );

  return (
    <div style={{ padding: 12 }}>
      <Typography.Title level={5} style={{ marginTop: 0, marginBottom: entrance ? 0 : undefined }}>
        {cave.name}
      </Typography.Title>
      {/* Picking an entrance selects its cave, which is what members look for; this line keeps the
          entrance it was reached through in view, so the panel does not read as if the marker
          pressed had been the cave's own. It waits for the entrance to be read: a read still running
          or one that failed is not an entrance without a name, so neither shows as "Unnamed". */}
      {entrance && (
        <Typography.Paragraph type="secondary" data-testid="selection-via-entrance">
          {t('map.viaEntrance', { name: entrance.name ?? t('features.unnamed') })}
        </Typography.Paragraph>
      )}
      <PanelSectionsMenu scope={scope} />
      {/* An entrance is a feature in its own right, so the sections hang off the thing that was
          actually clicked: a link recorded from an entrance names that entrance, not the cave it
          belongs to. The id comes from the selection rather than from the loaded entrance, so
          which entity the sections describe never depends on a list arriving. */}
      <SelectionSections
        scope={scope}
        subject={{
          entityId: selection.kind === 'entrance' ? selection.entranceId : cave.id,
          entityTitle:
            selection.kind === 'entrance' ? (entrance?.name ?? t('features.unnamed')) : cave.name,
          canEdit: false,
          details,
        }}
      />
    </div>
  );
}

function FeatureCard({ selection, scope }: { selection: FeatureSelection; scope: PanelScope }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const setSelection = useWorkspaceStore((s) => s.setSelection);
  const { data: envelope, isPending, isError, error, refetch } = useFeature(selection.featureId);
  const { data: featureTypes } = useFeatureTypes();
  // The rights held on this feature, not installation-wide: a member may write the one feature
  // they were given and nothing else, or everything but a feature held back from them.
  const rights = useFeatureRights(selection.featureId);
  const updateFeatureM = useUpdateFeature();
  const deleteFeatureM = useDeleteFeature();
  const [editing, setEditing] = useState(false);
  // The version of the feature the edit dialog was filled from, taken when it opens: the version
  // the cached reading was answered at, not the newest one filed for the feature. A read made
  // elsewhere, or a save whose re-read has not landed, files a newer one while the dialog is filled
  // from the older copy; a save that carried it would present that change as already seen and
  // write the older values over it.
  const openedAtVersion = useRef<string | undefined>(undefined);
  const startEditing = () => {
    openedAtVersion.current = versionReadWith(envelope);
    setEditing(true);
  };
  // The editor is removed the moment it closes (see below), which takes antd's return of focus
  // with it; the button that opened it is focused again by hand, so a keyboard user carries on
  // from where they were rather than from the top of the page.
  const editButton = useRef<HTMLButtonElement | HTMLAnchorElement>(null);
  const stopEditing = () => {
    setEditing(false);
    requestAnimationFrame(() => editButton.current?.focus());
  };

  const feature = envelope?.feature;
  const featureType = featureTypes?.find((x) => x.code === feature?.featureTypeCode);

  // Typed-property labels come from the type's schema; unknown keys show raw.
  const propertyRows = useMemo(() => {
    if (!feature || typeof feature.properties !== 'object' || feature.properties === null) {
      return [];
    }
    const typeCode = featureType?.code;
    const labels = new Map(
      parsePropertiesSchema(featureType?.propertiesSchema).map((f) => [
        f.key,
        typedFieldLabel(t, typeCode, f.key, f.label),
      ]),
    );
    return Object.entries(feature.properties as Record<string, unknown>).map(([key, value]) => ({
      key,
      label: labels.get(key) ?? key,
      value: typedValueText(t, typeCode, key, value),
    }));
  }, [feature, featureType, t]);

  if (isError && !envelope) {
    return (
      <SelectionReadFailed
        error={error}
        onRetry={refetch}
        title={t('map.selectionLoadFailed')}
        testId="feature-selection-load-failed"
      />
    );
  }

  if (isPending || !envelope || !feature) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin />
      </Flex>
    );
  }

  // Any feature id can land here (the list page and the envelope route are
  // cross-kind); caves and entrances have a richer card of their own.
  if (envelope.kind === 'cave') {
    return <CaveCard selection={{ kind: 'cave', caveId: feature.id }} scope={scope} />;
  }
  // An entrance that names no cave — its cave is not this reader's to open — stays on this card.
  if (envelope.kind === 'caveEntrance' && envelope.entrance?.caveFeatureId) {
    return (
      <CaveCard
        selection={{ kind: 'entrance', entranceId: feature.id, caveId: envelope.entrance.caveFeatureId }}
        scope={scope}
      />
    );
  }

  // Drawn from the installation-wide stand-in at first, so the card does not jump when the
  // feature's own answer arrives, but usable only once it has: the stand-in can be wrong both
  // ways for one feature. Its tags, attachments and history are editable only then too.
  const canEdit = envelope.kind === 'generic' && rights.canEdit;
  const canDelete = envelope.kind === 'generic' && rights.canDelete;
  const mayEditNow = canEdit && rights.settled;
  // A protected feature the viewer may not see exactly can arrive without geometry.
  // Multi* geometries (imported geodata) collapse to their base shape for display
  // and for constraining the edit modal's type options.
  const baseShapes: Record<string, 'Point' | 'LineString' | 'Polygon'> = {
    Point: 'Point',
    MultiPoint: 'Point',
    LineString: 'LineString',
    MultiLineString: 'LineString',
    Polygon: 'Polygon',
    MultiPolygon: 'Polygon',
  };
  const geometryType = feature.geometry ? (baseShapes[feature.geometry.type] ?? null) : null;

  const onEditSubmit = async (values: FeatureAttributeValues) => {
    try {
      await updateFeatureM.mutateAsync({
        id: feature.id,
        ifMatch: openedAtVersion.current,
        body: {
          name: values.name,
          featureTypeId: values.featureTypeId,
          geometry: feature.geometry,
          description: values.description,
          properties: values.properties as never,
          locationProtected: values.locationProtected,
          cavingGroupId: feature.cavingGroupId,
          visibility: values.visibility,
        },
      });
      surfaceFeaturesChanged();
      stopEditing();
      message.success(t('common.saved'));
    } catch (error) {
      // A stale version is worded once, by the application's conflict warning; a refusal worded
      // here beside it would contradict it. The dialog stays open with what was typed.
      if (!isConcurrencyConflict(error)) {
        message.error(featureProblemMessage(error, t));
      }
    }
  };

  const onDelete = async () => {
    try {
      await deleteFeatureM.mutateAsync(feature.id);
      surfaceFeaturesChanged();
      setSelection(null);
      message.success(t('common.deleted'));
    } catch (error) {
      // A stale version is answered by the application's conflict warning alone.
      if (!isConcurrencyConflict(error)) {
        message.error(featureProblemMessage(error, t, 'common.deleteFailed'));
      }
    }
  };

  const title = feature.name ?? featureType?.name ?? t('features.unnamed');

  const details = (
    <>
      {feature.omittedLocation && (
        <Alert type="warning" showIcon title={t('map.locationWithheld')} style={{ marginBottom: 12 }} />
      )}
      {!feature.omittedLocation && feature.approximateLocation && (
        <Alert type="warning" showIcon title={t('map.approximate')} style={{ marginBottom: 12 }} />
      )}
      <Descriptions column={1} size="small">
        <Descriptions.Item label={t('features.type')}>
          {featureType?.name ?? feature.featureTypeCode}
        </Descriptions.Item>
        {geometryType && (
          <Descriptions.Item label={t('features.geometry')}>
            {t(`features.geometryTypes.${geometryType}`)}
          </Descriptions.Item>
        )}
        {feature.description && (
          <Descriptions.Item label={t('features.description')}>{feature.description}</Descriptions.Item>
        )}
        {feature.parents.length > 0 && (
          <Descriptions.Item label={t('features.parent')}>
            {feature.parents.map((parent) => (
              <Tag key={parent.id}>{parent.name ?? t('features.unnamed')}</Tag>
            ))}
          </Descriptions.Item>
        )}
        {propertyRows.map((row) => (
          <Descriptions.Item key={row.key} label={row.label}>
            {row.value}
          </Descriptions.Item>
        ))}
        <Descriptions.Item label={t('features.visibility')}>
          <Tag>{t(`caves.visibilityValues.${feature.visibility}`)}</Tag>
        </Descriptions.Item>
      </Descriptions>
      <Flex gap={8} style={{ marginTop: 12 }} wrap>
        {feature.geometry && (
          <Button
            icon={<AimOutlined />}
            size="small"
            onClick={() => viewFitGeometry(feature.geometry!)}
          >
            {t('map.zoomTo')}
          </Button>
        )}
        <ShowAsGraphButton type="feature" id={feature.id} buttonType="default" />
        {canEdit && (
          <Button
            ref={editButton}
            icon={<EditOutlined />}
            size="small"
            disabled={!rights.settled}
            onClick={startEditing}
          >
            {t('features.edit')}
          </Button>
        )}
        {canDelete && (
          <Popconfirm
            title={t('features.deleteConfirm')}
            onConfirm={() => void onDelete()}
            okButtonProps={{ danger: true, loading: deleteFeatureM.isPending }}
            disabled={!rights.settled}
          >
            <Button icon={<DeleteOutlined />} size="small" danger disabled={!rights.settled}>
              {t('features.delete')}
            </Button>
          </Popconfirm>
        )}
      </Flex>
    </>
  );

  return (
    <div style={{ padding: 12 }}>
      <Typography.Title level={5} style={{ marginTop: 0 }}>
        {title}
      </Typography.Title>
      <PanelSectionsMenu scope={scope} />
      <SelectionSections
        scope={scope}
        subject={{
          entityId: feature.id,
          // The same name this panel puts at its top: a nameless feature still has to read as
          // something in the sentence a link is composed from.
          entityTitle: title,
          canEdit: mayEditNow,
          details,
          history: mayEditNow
            ? ({
                // Audit rows carry the kind-qualified entity name.
                entityType: 'Feature:Generic',
                onRestored: () => surfaceFeaturesChanged(),
              } satisfies HistoryRestore)
            : undefined,
        }}
      />
      {/*
        Mounted with the edit rather than kept mounted and closed: the editor makes a form
        store on its first render and gives it to a `Form` that only exists while the dialog
        is open, so a closed-but-mounted editor holds a store nothing is attached to. Made
        when the fields are, it never spends time in that state. The cost is that closing
        removes it at once instead of fading it out.
      */}
      {editing && (
        <FeatureEditModal
          open
          title={t('features.editFeature')}
          geometryType={geometryType}
          initial={{
            name: feature.name,
            featureTypeId: featureType ? Number(featureType.id) : undefined,
            description: feature.description,
            visibility: feature.visibility,
            locationProtected: feature.locationProtected,
            properties: (feature.properties ?? {}) as Record<string, unknown>,
          }}
          busy={updateFeatureM.isPending}
          onCancel={stopEditing}
          onSubmit={(values) => void onEditSubmit(values)}
        />
      )}
    </div>
  );
}
