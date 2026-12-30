// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';
import { Alert, App, Card, Spin, Statistic, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { useCreateDoor } from '../../api/hooks/access.ts';
import { useCreateFeature } from '../../api/hooks/features.ts';
import { useGenericFeatureTypes } from '../../api/hooks/taxonomies.ts';
import { useTerrainCatchment } from '../../api/hooks/terrainFlow.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';
import { showCatchment } from '../../map/catchmentLayer.ts';
import { fitGeoJsonGeometry } from '../../map/mapContext.ts';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';
import { surfaceFeaturesChanged } from '../../workspace/surfaceFeatureRefresh.ts';
import Button from '../Button.tsx';
import FeatureEditModal, { type FeatureAttributeValues } from '../features/FeatureEditModal.tsx';
import { featureProblemMessage } from '../features/featureProblems.ts';
import { groundText, hollowsText } from './terrainFlowText.ts';

const REFUSALS = ['not_covered', 'files_missing', 'no_position'] as const;

/**
 * The catchment above a place: asked for from the map's menu or from a feature's page, drawn on
 * the map, and described here with what it does not know.
 *
 * It is surface water only, worked out from the shape of the ground, and says so beside the figure
 * every time: on karst the water that reaches a sink may have come from another valley. Keeping
 * the outline is an ordinary feature made through the ordinary form, under the reader's own rights.
 * The outline ends at the place it was asked for, so one drawn above a protected feature is offered
 * with its own location protected.
 */
export default function CatchmentCard() {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const question = useWorkspaceStore((s) => s.catchmentQuestion);
  const ask = useWorkspaceStore((s) => s.askCatchment);
  const { unbound: mayCreate } = useCreateDoor('features');
  const create = useCreateFeature();
  // Offered as the kind that claims nothing: a catchment is not a karst area, and one kept as such
  // would be counted among them.
  const generic = useGenericFeatureTypes().data?.find((type) => type.code === 'generic');
  const { mutate, reset, data, isPending, error } = useTerrainCatchment();
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    setSaving(false);
    showCatchment(null);
    reset();
    if (question === null) {
      return undefined;
    }
    // An answer that arrives after another place was asked about, or the card was closed, is not
    // drawn: the callbacks below belong to this question alone.
    let current = true;
    mutate(question, {
      onSuccess: (answer) => {
        if (!current) return;
        showCatchment(answer);
        if ('featureId' in question) {
          fitGeoJsonGeometry(answer.outline);
        }
      },
    });
    return () => {
      current = false;
    };
  }, [question, mutate, reset]);

  // Leaving the map takes the outline away with it.
  useEffect(() => () => showCatchment(null), []);

  if (question === null) {
    return null;
  }

  const refusal = REFUSALS.find((code) => error instanceof ApiError && error.code === `terrain_flow.${code}`);
  const metres = (value: number) =>
    t('terrainProfile.unitMetres', { value: formatFigure(value, i18n.language, 0) });

  const save = async (values: FeatureAttributeValues) => {
    if (!data) {
      return;
    }
    try {
      await create.mutateAsync({
        kind: 'generic',
        name: values.name,
        featureTypeId: values.featureTypeId,
        geometry: data.outline,
        description: values.description,
        properties: values.properties as never,
        parents: values.primaryParentId ? [{ parentId: values.primaryParentId, isPrimary: true }] : null,
        locationProtected: values.locationProtected,
        cavingGroupId: null,
        visibility: values.visibility,
      });
      surfaceFeaturesChanged();
      message.success(t('common.saved'));
      setSaving(false);
    } catch (failure) {
      message.error(featureProblemMessage(failure, t));
    }
  };

  return (
    <Card
      size="small"
      className="catchment-card map-chrome"
      data-testid="catchment-card"
      title={t('terrainFlow.catchment.title')}
      extra={
        <Button size="small" type="text" onClick={() => ask(null)} data-testid="catchment-close">
          {t('common.close')}
        </Button>
      }
    >
      {isPending && <Spin />}
      {error && (
        <Alert
          type="warning"
          showIcon
          data-testid="catchment-refusal"
          title={refusal ? t(`terrainFlow.catchment.refusals.${refusal}`) : t('terrainFlow.catchment.failed')}
        />
      )}
      {data && (
        <>
          <Statistic
            title={data.reachesEdge ? t('terrainFlow.catchment.atLeast') : t('terrainFlow.catchment.size')}
            value={groundText(t, i18n.language, data.areaM2)}
          />
          {data.reachesEdge && (
            <Alert
              type="warning"
              showIcon
              style={{ margin: '8px 0' }}
              data-testid="catchment-edge"
              title={t('terrainFlow.catchment.reachesEdge')}
            />
          )}
          <Typography.Paragraph type="secondary" className="hint-text" style={{ marginBottom: 8 }}>
            {[
              data.movedMeters === null
                ? t('terrainFlow.catchment.fromOutline')
                : t('terrainFlow.catchment.moved', {
                    distance: metres(data.movedMeters),
                    cell: metres(data.cellMeters),
                  }),
              data.endsHere
                ? t('terrainFlow.catchment.endsHere')
                : data.stopsAtEdge
                  ? t('terrainFlow.catchment.stopsAtEdge')
                  : t('terrainFlow.catchment.runsOn'),
              t('terrainFlow.catchment.run', {
                hollows: hollowsText(t, i18n.language, data),
                date: data.computedAt ? new Date(data.computedAt).toLocaleDateString(i18n.resolvedLanguage) : '—',
              }),
            ].join(' ')}
          </Typography.Paragraph>
          <Typography.Paragraph data-testid="catchment-caveat" style={{ marginBottom: 8 }}>
            {t('terrainFlow.catchment.caveat')}
          </Typography.Paragraph>
          {data.sourceIsProtected && (
            <Alert
              type="warning"
              showIcon
              style={{ marginBottom: 8 }}
              data-testid="catchment-protected"
              title={t('terrainFlow.catchment.protected')}
            />
          )}
          {mayCreate && (
            <Button size="small" onClick={() => setSaving(true)} data-testid="catchment-save">
              {t('terrainFlow.catchment.save')}
            </Button>
          )}
          <FeatureEditModal
            open={saving}
            title={t('terrainFlow.catchment.save')}
            geometryType="Polygon"
            withParent
            busy={create.isPending}
            initial={{
              name: t('terrainFlow.catchment.name'),
              // Whoever may read the saved feature reads this too. The size of a catchment would
              // point at the place it was drawn for, so of a protected one it is not written down.
              description: data.sourceIsProtected
                ? t('terrainFlow.catchment.descriptionProtected', {
                    cell: metres(data.cellMeters),
                    hollows: hollowsText(t, i18n.language, data),
                  })
                : t('terrainFlow.catchment.description', {
                    cell: metres(data.cellMeters),
                    hollows: hollowsText(t, i18n.language, data),
                    size: groundText(t, i18n.language, data.areaM2),
                  }),
              featureTypeId: generic?.id,
              locationProtected: data.sourceIsProtected,
            }}
            onCancel={() => setSaving(false)}
            onSubmit={(values) => void save(values)}
          />
        </>
      )}
    </Card>
  );
}
