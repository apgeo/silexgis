// SPDX-License-Identifier: AGPL-3.0-or-later
import { useRef } from 'react';
import { AutoComplete, Flex, Input, Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { useCaveTypes, useRegistryFacets, useRockTypes } from '../../api/hooks.ts';
import ObjectSelector from '../../components/selector/ObjectSelector.tsx';
import { anchorScopes } from '../../filters/spatial.ts';
import { registryScopeQuery, type RegistryScope } from '../../components/statistics/registryStatisticsFilter.ts';

interface RegistryScopeControlsProps {
  /** The narrowing in force, as the address carries it. */
  scope: RegistryScope;
  /** Applies a change of one narrowing. The others stand. */
  onChange: (change: Partial<RegistryScope>) => void;
  /** What the screen's controls are named by: `registry-regions` gives `registry-regions-region`. */
  testIdPrefix: string;
}

/** Areas and nothing else: the only features a figure can be counted within. */
const AreaScopes = anchorScopes('area').slice(0, 1);

/**
 * What narrows a registry statistic, once for every screen that has one: the area, the cave type,
 * the rock and the region.
 *
 * <p>
 * Beside each cave type, rock and region stands how many caves choosing it would leave, with the
 * other narrowings as they are. The numbers are the server's, counted over the caves this reader
 * may read — and for the regions over those they may also place, as the breakdown by region is, so
 * the list gives away no more than that screen does. A region is offered only where such a cave
 * stands in it, and any other may still be typed.
 * </p>
 */
export default function RegistryScopeControls({ scope, onChange, testIdPrefix }: RegistryScopeControlsProps) {
  const { t } = useTranslation();
  const { data: caveTypes } = useCaveTypes();
  const { data: rockTypes } = useRockTypes();
  const { data: counts } = useRegistryFacets(registryScopeQuery(scope));

  const counted = (
    entries: readonly { id: number | string; name: string }[] | undefined,
    facet: readonly { id: number | string; caveCount: number }[] | undefined,
  ) => {
    const byId = new Map(facet?.map((entry) => [Number(entry.id), entry.caveCount]));
    return entries?.map((entry) => ({
      value: Number(entry.id),
      label: entry.name,
      // An entry the answer has no row for is one no cave would be left by, which is a count.
      count: facet === undefined ? undefined : (byId.get(Number(entry.id)) ?? 0),
    }));
  };

  return (
    <>
      <div>
        <Typography.Text type="secondary">{t('registryStats.area')}</Typography.Text>
        <div style={{ width: 220 }}>
          <ObjectSelector
            scopes={AreaScopes}
            presentation="dropdown"
            allowClear
            pageSize={8}
            sorts={[]}
            placeholder={t('registryStats.areaPlaceholder')}
            aria-label={t('registryStats.areaPlaceholder')}
            value={scope.areaId ?? null}
            onChange={(value) => onChange({ areaId: typeof value === 'string' ? value : undefined })}
            data-testid={`${testIdPrefix}-area`}
          />
        </div>
      </div>
      <label>
        <Typography.Text type="secondary">{t('registryStats.caveType')}</Typography.Text>
        <Select
          data-testid={`${testIdPrefix}-cave-type`}
          allowClear
          style={{ width: 200, display: 'block' }}
          placeholder={t('registryStats.anyValue')}
          value={scope.caveTypeId}
          onChange={(value?: number) => onChange({ caveTypeId: value })}
          options={counted(caveTypes, counts?.caveTypes)}
          optionRender={(option) => <CountedChoice name={option.label} count={option.data.count} />}
        />
      </label>
      <label>
        <Typography.Text type="secondary">{t('registryStats.rockType')}</Typography.Text>
        <Select
          data-testid={`${testIdPrefix}-rock-type`}
          allowClear
          style={{ width: 200, display: 'block' }}
          placeholder={t('registryStats.anyValue')}
          value={scope.rockTypeId}
          onChange={(value?: number) => onChange({ rockTypeId: value })}
          options={counted(rockTypes, counts?.rockTypes)}
          optionRender={(option) => <CountedChoice name={option.label} count={option.data.count} />}
        />
      </label>
      <label>
        <Typography.Text type="secondary">{t('registryStats.region')}</Typography.Text>
        <RegionInput
          // Keyed on the narrowing in force so the box follows the address rather than only
          // seeding from it: the value lives in the URL, and a Back navigation that changed it
          // would otherwise leave the previous text sitting in a field nothing is filtering by.
          // Keyed rather than controlled so typing does not re-render the page per keystroke.
          key={scope.region ?? ''}
          region={scope.region}
          regions={counts?.regions ?? NoRegions}
          onChange={(region) => onChange({ region })}
          testId={`${testIdPrefix}-region`}
        />
      </label>
    </>
  );
}

const NoRegions: readonly { region: string; caveCount: number }[] = [];

/** One entry of a list, with how many caves choosing it would leave at the end of its row. */
function CountedChoice({ name, count }: { name: React.ReactNode; count: number | undefined }) {
  return (
    <Flex justify="space-between" gap={12}>
      <span style={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{name}</span>
      {count !== undefined && <Typography.Text type="secondary">{count.toLocaleString()}</Typography.Text>}
    </Flex>
  );
}

/** The region's box: typed, or picked from the regions there are. Asked once it is finished with. */
function RegionInput({
  region,
  regions,
  onChange,
  testId,
}: {
  region: string | undefined;
  regions: readonly { region: string; caveCount: number }[];
  onChange: (region: string | undefined) => void;
  testId: string;
}) {
  const { t } = useTranslation();
  // A press of Enter on a row of the list reaches the box as well, still holding the words typed so
  // far. The row is what was meant, so the box says nothing of its own until it is typed in again.
  const picked = useRef(false);

  const finish = (text: string) => {
    const asked = text.trim() || undefined;
    if (!picked.current && asked !== region) {
      onChange(asked);
    }
  };

  return (
    <AutoComplete
      defaultValue={region}
      defaultActiveFirstOption={false}
      popupMatchSelectWidth={false}
      style={{ width: 200, display: 'block' }}
      options={regions.map((entry) => ({ value: entry.region, label: entry.region, count: entry.caveCount }))}
      optionRender={(option) => <CountedChoice name={option.label} count={option.data.count} />}
      showSearch={{
        filterOption: (typed, option) =>
          (option?.value ?? '').toLocaleLowerCase().includes(typed.trim().toLocaleLowerCase()),
        onSearch: () => {
          picked.current = false;
        },
      }}
      onSelect={(value: string) => {
        picked.current = true;
        onChange(value);
      }}
    >
      <Input
        data-testid={testId}
        allowClear
        placeholder={t('registryStats.regionPlaceholder')}
        onBlur={(event) => finish(event.target.value)}
        // The box hears Enter before the list does, so it waits until the list has had its say.
        onPressEnter={(event) => {
          const text = event.currentTarget.value;
          queueMicrotask(() => finish(text));
        }}
      />
    </AutoComplete>
  );
}
