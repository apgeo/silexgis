// SPDX-License-Identifier: AGPL-3.0-or-later
import { useRef, useState } from 'react';
import { Select, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import {
  useTripFacetSearch,
  type TripFacetValue,
  type TripLogFacetParams,
  type TripOpenFacet,
} from '../../api/hooks.ts';
import { useDebouncedValue } from '../../hooks/useDebouncedValue.ts';
import { countedLabel } from './tripFacetLabels.ts';

/** The server's own bound on what is typed. */
const MaxSearchLength = 200;

interface Props {
  facet: TripOpenFacet;
  /** The values offered before anything is typed: the most-reached, and whatever is chosen. */
  offered: TripFacetValue[] | undefined;
  chosen: string[];
  /** The narrowings in force, so what is found is counted under them like what is offered. */
  narrowings: TripLogFacetParams;
  onChange: (values: string[]) => void;
  label: string;
  testId: string;
}

/**
 * One of the two filters that name rows — a person, an area — rather than words of a vocabulary.
 *
 * It opens on the values the listing already counted and, once somebody types, on the ones the
 * server finds by name among everything it could have counted. The server searches and not this
 * control, because the counted values stop at a cap: matching only what was sent would say "no
 * such person" about somebody who was on thirty of these trips.
 */
export default function TripOpenFacetSelect({
  facet,
  offered,
  chosen,
  narrowings,
  onChange,
  label,
  testId,
}: Props) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const word = typed.trim();
  const settled = useDebouncedValue(word);
  const { data: found, isFetching } = useTripFacetSearch(facet, settled, narrowings);

  // A value found by name is chosen before the counts that would name it have been asked for
  // again, so what was found is remembered: a tag must not read as an identifier in between.
  const names = useRef(new Map<string, string>());
  for (const value of [...(offered ?? []), ...(found?.values ?? [])]) {
    names.current.set(value.value, countedLabel(value.label ?? value.value, value.count));
  }
  const labelled = (value: string) => ({
    value,
    label: names.current.get(value) ?? countedLabel(value, 0),
  });

  // What was found belongs to the settled word. Until that is the word in the box, the answer to
  // the one before is not shown as though it answered this one.
  const searching = word !== '';
  const answered = searching && word === settled && found !== undefined && !isFetching;
  // A chosen value the counts no longer reach is still listed while nothing is typed, because the
  // list is where a choice hidden behind "+2" is let go of.
  const counted = (offered ?? []).map((value) => value.value);
  const values = searching
    ? answered
      ? found.values.map((value) => value.value)
      : []
    : [...counted, ...chosen.filter((value) => !counted.includes(value))];
  const pending = searching && !answered;

  return (
    <Select
      mode="multiple"
      labelInValue
      allowClear
      showSearch
      filterOption={false}
      searchValue={typed}
      onSearch={(next) => setTyped(next.slice(0, MaxSearchLength))}
      onOpenChange={(open) => {
        if (!open) {
          setTyped('');
        }
      }}
      maxTagCount="responsive"
      style={{ minWidth: 200, maxWidth: 320 }}
      data-testid={testId}
      placeholder={label}
      aria-label={label}
      loading={pending}
      notFoundContent={pending ? t('common.loading') : undefined}
      value={chosen.map(labelled)}
      options={values.map(labelled)}
      onChange={(next: { value: string }[]) => {
        setTyped('');
        onChange(next.map((value) => value.value));
      }}
      popupRender={(menu) => (
        <>
          {menu}
          {answered && found.more && (
            <Typography.Text type="secondary" style={{ display: 'block', padding: '4px 12px' }}>
              {t('trips.filters.moreFound')}
            </Typography.Text>
          )}
        </>
      )}
    />
  );
}
