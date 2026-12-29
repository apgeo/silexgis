// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, InputNumber, Modal, Radio, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { useFeatures } from '../../api/hooks/features.ts';
import {
  useRunTerrainFlow,
  type TerrainFlowAvailability,
  type TerrainFlowRunRequest,
} from '../../api/hooks/terrainFlow.ts';
import { terrainFlowRefusalText } from '../../components/map/terrainFlowText.ts';
import { featureListToken } from '../../filters/featureList.ts';
import { useDebouncedValue } from '../../hooks/useDebouncedValue.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';

/** Only areas are offered, narrowed by the server so that a page of matches is a page of areas. */
const AREA_CATEGORY_FILTER = featureListToken({ controls: { category: 'area' }, extra: [] });

interface Props {
  limits: TerrainFlowAvailability;
  onClose: () => void;
}

/**
 * Asking for water to be followed over an area: which one, at what cell size, how much ground
 * round it, and what to do with closed hollows.
 *
 * Keeping the hollows is the choice made beforehand: on karst a doline takes the water in, and a
 * run that filled it would draw a stream across it. Whether the area can be used is the server's
 * to say, and a refusal this application has no words for is shown in the server's, which name
 * the limit.
 */
export default function TerrainFlowRunForm({ limits, onClose }: Props) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const run = useRunTerrainFlow();
  const [typed, setTyped] = useState('');
  const search = useDebouncedValue(typed);
  const [area, setArea] = useState<{ value: string; label: string } | null>(null);
  const [cellMeters, setCellMeters] = useState<number | null>(25);
  const [marginMeters, setMarginMeters] = useState<number | null>(limits.defaultMarginMeters);
  const [depressions, setDepressions] = useState<NonNullable<TerrainFlowRunRequest['depressions']>>('keep');
  const [shallowMeters, setShallowMeters] = useState<number | null>(0);
  const [refusal, setRefusal] = useState<string | null>(null);

  const { data, isFetching } = useFeatures(
    { search: search.trim(), filter: AREA_CATEGORY_FILTER, pageSize: 50 },
    search.trim().length > 0,
  );
  const options = (data?.items ?? [])
    .filter((feature) => feature.geometry?.type === 'Polygon' || feature.geometry?.type === 'MultiPolygon')
    .map((feature) => ({ value: feature.id, label: feature.name ?? feature.id }));

  const start = async () => {
    if (area === null || cellMeters === null) {
      return;
    }
    setRefusal(null);
    try {
      await run.mutateAsync({
        areaFeatureId: area.value,
        cellMeters,
        marginMeters: marginMeters ?? limits.defaultMarginMeters,
        depressions,
        shallowMeters: depressions === 'keep' ? (shallowMeters ?? 0) : 0,
      });
      message.success(t('terrainFlow.run.queued'));
      onClose();
    } catch (error) {
      setRefusal(
        error instanceof ApiError
          ? terrainFlowRefusalText(t, error.code, error.detail)
          : t('terrainFlow.run.failed'),
      );
    }
  };

  return (
    <Modal
      open
      title={t('terrainFlow.run.title')}
      onCancel={onClose}
      okText={t('terrainFlow.run.start')}
      cancelText={t('common.cancel')}
      onOk={() => void start()}
      okButtonProps={{
        disabled: area === null || cellMeters === null,
        loading: run.isPending,
        'data-testid': 'terrain-flow-run-start',
      }}
      destroyOnHidden
    >
      <Flex vertical gap={12} data-testid="terrain-flow-run-form">
        <label>
          <Typography.Text type="secondary">{t('terrainFlow.run.area')}</Typography.Text>
          <Select
            aria-label={t('terrainFlow.run.area')}
            data-testid="terrain-flow-run-area"
            style={{ width: '100%', display: 'block' }}
            showSearch
            labelInValue
            filterOption={false}
            placeholder={t('terrainFlow.run.areaPlaceholder')}
            notFoundContent={search.trim() === '' ? t('terrainFlow.run.areaPlaceholder') : t('terrainFlow.run.noArea')}
            loading={isFetching}
            value={area}
            onSearch={setTyped}
            onChange={(next: { value: string; label: string } | null) => setArea(next)}
            options={options}
          />
        </label>
        <Flex gap={12} wrap>
          <label>
            <Typography.Text type="secondary">{t('terrainFlow.run.cell')}</Typography.Text>
            <InputNumber
              aria-label={t('terrainFlow.run.cell')}
              min={limits.minCellMeters}
              max={limits.maxCellMeters}
              value={cellMeters}
              onChange={setCellMeters}
              style={{ width: 160, display: 'block' }}
            />
          </label>
          <label>
            <Typography.Text type="secondary">{t('terrainFlow.run.margin')}</Typography.Text>
            <InputNumber
              aria-label={t('terrainFlow.run.margin')}
              min={0}
              max={limits.maxMarginMeters}
              value={marginMeters}
              onChange={setMarginMeters}
              style={{ width: 160, display: 'block' }}
            />
          </label>
        </Flex>
        <Typography.Text type="secondary" className="hint-text">
          {t('terrainFlow.run.sizeHint', { cells: formatFigure(limits.maxCells, i18n.language, 0) })}
        </Typography.Text>
        <div>
          <Typography.Text type="secondary">{t('terrainFlow.run.hollows')}</Typography.Text>
          <Radio.Group
            aria-label={t('terrainFlow.run.hollows')}
            value={depressions}
            onChange={(e) => setDepressions(e.target.value as typeof depressions)}
            style={{ display: 'flex', flexDirection: 'column', gap: 4 }}
            options={[
              { value: 'keep', label: t('terrainFlow.run.keep') },
              { value: 'fill', label: t('terrainFlow.run.fill') },
            ]}
          />
        </div>
        {depressions === 'keep' && (
          <label>
            <Typography.Text type="secondary">{t('terrainFlow.run.shallow')}</Typography.Text>
            <InputNumber
              aria-label={t('terrainFlow.run.shallow')}
              min={0}
              max={limits.maxShallowMeters}
              step={0.5}
              value={shallowMeters}
              onChange={setShallowMeters}
              style={{ width: 160, display: 'block' }}
            />
            <Typography.Text type="secondary" className="hint-text">{t('terrainFlow.run.shallowHint')}</Typography.Text>
          </label>
        )}
        {refusal && <Alert type="error" showIcon data-testid="terrain-flow-run-refusal" title={refusal} />}
      </Flex>
    </Modal>
  );
}
