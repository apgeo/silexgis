// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';
import { Alert, App, Flex, InputNumber, Modal, Radio, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { useFeatures } from '../../api/hooks/features.ts';
import {
  useRunTerrainSearch,
  useTerrainSearchOptions,
  type TerrainSearchKind,
  type TerrainSearchParameters,
} from '../../api/hooks/terrainSearch.ts';
import { featureListToken } from '../../filters/featureList.ts';
import { useDebouncedValue } from '../../hooks/useDebouncedValue.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';
import { askRefusalText, searchFailureText } from './terrainSearchWords.ts';

/** Areas only, narrowed on the server: narrowing a page that has come back would lose the areas beyond it. */
const AREAS = featureListToken({ controls: { category: 'area' }, extra: [] });

/** The thresholds each kind is asked with, in the order they are shown. */
const FIELDS: Record<TerrainSearchKind, (keyof TerrainSearchParameters)[]> = {
  depressions: ['minDepthM', 'minAreaM2', 'maxAreaM2', 'minRoundness'],
  entrances: ['minDepthM', 'minAreaM2', 'maxAreaM2', 'minSideSteepnessDegrees', 'minDropSteepnessDegrees'],
};

interface Props {
  onClose: () => void;
  onStarted: (id: string) => void;
}

/**
 * Asking for a search: over which area, for what, and with which thresholds.
 *
 * What can be searched for there, and the figures to start from, come from the server once an area
 * is chosen: they depend on how finely the ground under it was measured. Where a kind cannot be
 * searched for the reason is written beside it.
 */
export default function TerrainSearchRunForm({ onClose, onStarted }: Props) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const run = useRunTerrainSearch();
  const [typed, setTyped] = useState('');
  const search = useDebouncedValue(typed);
  const [area, setArea] = useState<{ value: string; label: string } | null>(null);
  const [kind, setKind] = useState<TerrainSearchKind>('depressions');
  const [cellMeters, setCellMeters] = useState<number | null>(null);
  const [parameters, setParameters] = useState<TerrainSearchParameters | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);

  const { data: areas, isFetching } = useFeatures(
    { search: search.trim(), filter: AREAS, pageSize: 50 },
    search.trim().length > 0,
  );
  const { data: options, isFetching: optionsLoading, isError: optionsFailed } = useTerrainSearchOptions(area?.value ?? null);
  const start = options?.starts.find((candidate) => candidate.kind === kind);

  // The figures to start from replace what stands in the form whenever the area or the kind
  // changes: thresholds typed for one ground are not a choice about another.
  useEffect(() => {
    setCellMeters(start?.cellMeters ?? null);
    setParameters(start?.parameters ?? null);
    setRefusal(null);
  }, [start]);

  const complete =
    parameters !== null &&
    cellMeters !== null &&
    FIELDS[kind].every((field) => parameters[field] !== null || (field === 'maxAreaM2' && kind === 'depressions'));

  const ask = async () => {
    if (area === null || !complete) {
      return;
    }
    setRefusal(null);
    try {
      const queued = await run.mutateAsync({ kind, areaFeatureId: area.value, cellMeters, parameters });
      message.success(t('terrainSearch.form.queued'));
      onStarted(queued.id);
    } catch (error) {
      setRefusal(
        error instanceof ApiError
          ? askRefusalText(t, error.code, error.detail)
          : t('terrainSearch.form.failed'),
      );
    }
  };

  return (
    <Modal
      open
      title={t('terrainSearch.form.title')}
      onCancel={onClose}
      okText={t('terrainSearch.form.start')}
      cancelText={t('common.cancel')}
      onOk={() => void ask()}
      okButtonProps={{
        disabled: area === null || !complete || !options?.available,
        loading: run.isPending,
        'data-testid': 'terrain-search-start',
      }}
      destroyOnHidden
    >
      <Flex vertical gap={12} data-testid="terrain-search-form">
        <label>
          <Typography.Text type="secondary">{t('terrainSearch.form.area')}</Typography.Text>
          <Select
            aria-label={t('terrainSearch.form.area')}
            data-testid="terrain-search-area"
            style={{ width: '100%', display: 'block' }}
            showSearch
            labelInValue
            filterOption={false}
            placeholder={t('terrainSearch.form.areaPlaceholder')}
            notFoundContent={search.trim() === '' ? t('terrainSearch.form.areaPlaceholder') : t('terrainSearch.form.noArea')}
            loading={isFetching}
            value={area}
            onSearch={setTyped}
            onChange={(next: { value: string; label: string } | null) => setArea(next)}
            options={(areas?.items ?? [])
              .filter((feature) => feature.geometry?.type === 'Polygon' || feature.geometry?.type === 'MultiPolygon')
              .map((feature) => ({ value: feature.id, label: feature.name ?? feature.id }))}
          />
        </label>
        {optionsFailed && <Alert type="error" showIcon title={t('terrainSearch.form.optionsFailed')} />}
        {options && !options.available && (
          <Alert
            type="warning"
            showIcon
            data-testid="terrain-search-unavailable"
            title={searchFailureText(t, 'analysis_unavailable')}
          />
        )}
        {options?.available && (
          <>
            {options.resolutionM !== null && (
              <Typography.Text data-testid="terrain-search-resolution">
                {t(options.resolutionStated ? 'terrainSearch.form.resolution' : 'terrainSearch.form.resolutionUnstated', {
                  meters: formatFigure(options.resolutionM, i18n.language, 1),
                })}
              </Typography.Text>
            )}
            {options.coarse && (
              <Alert type="warning" showIcon data-testid="terrain-search-coarse" title={t('terrainSearch.coarse')} />
            )}
            <Radio.Group value={kind} onChange={(event) => setKind(event.target.value as TerrainSearchKind)}>
              <Flex vertical gap={4}>
                {options.starts.map((candidate) => (
                  <Radio
                    key={candidate.kind}
                    value={candidate.kind}
                    disabled={candidate.refusal !== null}
                    data-testid={`terrain-search-kind-${candidate.kind}`}
                  >
                    {t(`terrainSearch.kinds.${candidate.kind}`)}
                    {candidate.refusal !== null && (
                      <Typography.Text type="secondary" className="hint-text" style={{ display: 'block' }}>
                        {t(`terrainSearch.cannot.${candidate.refusal}`)}
                      </Typography.Text>
                    )}
                  </Radio>
                ))}
              </Flex>
            </Radio.Group>
            {start && start.refusal === null && parameters !== null && (
              <>
                <Typography.Text type="secondary" className="hint-text">{t('terrainSearch.form.startingPoints')}</Typography.Text>
                <Flex wrap gap={12}>
                  <label>
                    <Typography.Text type="secondary">{t('terrainSearch.form.cell')}</Typography.Text>
                    <InputNumber
                      aria-label={t('terrainSearch.form.cell')}
                      data-testid="terrain-search-cell"
                      min={options.minCellMeters}
                      max={options.maxCellMeters}
                      value={cellMeters}
                      onChange={setCellMeters}
                      style={{ width: 200, display: 'block' }}
                    />
                  </label>
                  {FIELDS[kind].map((field) => (
                    <label key={field}>
                      <Typography.Text type="secondary">{t(`terrainSearch.parameters.${field}`)}</Typography.Text>
                      <InputNumber
                        aria-label={t(`terrainSearch.parameters.${field}`)}
                        data-testid={`terrain-search-${field}`}
                        min={0}
                        step={field === 'minRoundness' ? 0.05 : undefined}
                        value={parameters[field]}
                        onChange={(value) => setParameters({ ...parameters, [field]: value })}
                        style={{ width: 200, display: 'block' }}
                      />
                    </label>
                  ))}
                </Flex>
              </>
            )}
          </>
        )}
        {optionsLoading && <Typography.Text type="secondary">{t('common.loading')}</Typography.Text>}
        {refusal && <Alert type="error" showIcon data-testid="terrain-search-refusal" title={refusal} />}
      </Flex>
    </Modal>
  );
}
