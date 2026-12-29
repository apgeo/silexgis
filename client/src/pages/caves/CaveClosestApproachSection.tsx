// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useState } from 'react';
import { Alert, Card, Col, Empty, Row, Statistic, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { ApiError } from '../../api/client.ts';
import { useClosestApproach } from '../../api/hooks.ts';
import type { components } from '../../api/schema';
import ObjectSelector from '../../components/selector/ObjectSelector.tsx';
import type { SelectorScope } from '../../filters/selection.ts';
import {
  setClosestApproachLine,
  type ClosestApproachLine,
} from '../../workspace/closestApproachLine.ts';

interface CaveClosestApproachSectionProps {
  caveId: string;
}

/** The other end of a closest approach is always another cave, never an entrance or a spring. */
const OTHER_CAVE_SCOPES: readonly SelectorScope[] = [
  { id: 'caves', labelKey: 'filters.scopes.caves', world: 'feature', where: { field: 'kind', value: 'cave' } },
];

/**
 * How close this cave comes to another one: the shortest line between the two caves' line work in
 * three dimensions, with that distance split into how far apart the two ends are on the ground and
 * how far apart they are vertically, and the bearing from one end to the other.
 *
 * <p>
 * The horizontal figure is the plan separation of the two ends of that shortest line — not the
 * shortest plan distance between the caves, which is a different pair of points and a smaller
 * number. Saying which is which matters: a caver reading "40 m apart" wants to know whether that is
 * across or down.
 * </p>
 *
 * <p>
 * <b>Nothing appears at all unless this reader may place both caves exactly.</b> The server gives a
 * distance only then — never a rounded one and never one snapped to a grid, because a snapped
 * answer is still an answer and the same pair asked from two vantage points would triangulate away
 * whatever the snapping hid. A refusal is spelled as "no such cave", so this section shows the same
 * nothing for a guarded cave as for a cave that was never created.
 * </p>
 *
 * <p>
 * <b>The number is only half the answer.</b> What a caver is asking, when they ask how close two
 * caves come, is where — because that is where one would dig to connect them. So the measured line
 * is announced to the views that can draw it: the flat map draws its plan, and the 3D scene draws
 * it through the rock at the depths its two ends were surveyed at. It is announced rather than
 * drawn here, because this page has no map on it and must not know which views are open.
 * </p>
 *
 * <p>
 * The measurement is made in the installation's working coordinate system. Three-dimensional
 * distance adds the ordinates as it finds them, so over stored longitude, latitude and metres of
 * depth it would return a number that is very nearly just the height difference — two caves a
 * kilometre apart on the ground and forty metres apart vertically would be reported as forty
 * metres from each other.
 * </p>
 */
export default function CaveClosestApproachSection({ caveId }: CaveClosestApproachSectionProps) {
  const { t } = useTranslation();
  const [other, setOther] = useState<string | undefined>();
  const { data, isLoading, isError, error } = useClosestApproach(caveId, other);

  // A cave is not offered as its own other end. Only a courtesy: which pairs are measured at all is
  // the server's decision, made on both caves, whatever this list happened to offer.
  const notOffered = useMemo(() => [caveId], [caveId]);

  return (
    <Card title={t('closestApproach.title')} style={{ marginBottom: 16 }}>
      <div style={{ maxWidth: 420 }}>
        <ObjectSelector
          scopes={OTHER_CAVE_SCOPES}
          presentation="dropdown"
          allowClear
          exclude={notOffered}
          pageSize={8}
          sorts={[]}
          placeholder={t('closestApproach.pickOther')}
          aria-label={t('closestApproach.pickOther')}
          value={other ?? null}
          onChange={(value) => setOther(typeof value === 'string' ? value : undefined)}
          data-testid="closest-approach-other"
        />
      </div>

      {other && <Body data={data} isError={isError} error={error} isLoading={isLoading} />}
      {!other && (
        <Empty
          image={Empty.PRESENTED_IMAGE_SIMPLE}
          description={t('closestApproach.pickOtherHint')}
          style={{ marginTop: 16 }}
        />
      )}
    </Card>
  );
}

type ClosestApproachInput = components['schemas']['ClosestApproachInputDto'];

interface BodyProps {
  data: ReturnType<typeof useClosestApproach>['data'];
  isError: boolean;
  error: unknown;
  isLoading: boolean;
}

/**
 * The refusal for a pair whose surveys are too large to measure against each other in one request.
 * Only ever sent after both caves passed the server's gate, so saying it reveals nothing the
 * reader could not already see.
 */
const TOO_COSTLY_CODE = 'cave.closest_approach_too_costly';

function Body({ data, isError, error, isLoading }: BodyProps) {
  const { t, i18n } = useTranslation();

  const unitMetres = t('closestApproach.unitMetres');

  // The line belongs to a pair, and a new pair makes the old one meaningless, so arriving here
  // takes down whatever was drawn before — including on a mount with nothing measured yet, since
  // `drawnLine` answers null for that.
  //
  // Leaving the page deliberately does not take it down. The flat map and the 3D scene are
  // separate routes from a cave's page, so only one of them is ever mounted: clearing on the way
  // out ran the cleanup before the arriving view's effects, which meant the line this section
  // exists to publish could never once be drawn in a browser. It stays up until the reader picks
  // another pair, opens another cave, or turns the layer off — the same rule the overburden mark
  // follows, and for the same reason.
  useEffect(() => {
    setClosestApproachLine(drawnLine(data, unitMetres));
  }, [data, unitMetres]);

  // A cave this reader may not place, one they may not read, and one that never existed all arrive
  // here identically, and are said in one sentence for the same reason the server answers them in
  // one way: distinguishing them would say which caves are being kept from whom.
  if (isError && error instanceof ApiError && error.code === TOO_COSTLY_CODE) {
    return (
      <Alert
        type="warning"
        showIcon
        style={{ marginTop: 16 }}
        title={t('closestApproach.tooCostly')}
        data-testid="closest-approach-too-costly"
      />
    );
  }

  if (isError) {
    return (
      <Alert
        type="info"
        showIcon
        style={{ marginTop: 16 }}
        title={t('closestApproach.unavailable')}
        description={t('closestApproach.unavailableWhy')}
      />
    );
  }

  if (isLoading || !data) {
    return <Statistic title={t('closestApproach.distance')} value="—" loading style={{ marginTop: 16 }} />;
  }

  if (data.absence !== 'none') {
    // An absence with its reason, never a blank where a number belongs: "no depths were recorded"
    // and "there is no line work" are different answers, and both differ from "not yet compared".
    return (
      <Alert
        type="warning"
        showIcon
        style={{ marginTop: 16 }}
        title={t(`closestApproach.absence.${data.absence}`)}
      />
    );
  }

  // The pair is reported lowest id first however it was asked for, so which end of the bearing is
  // "from" is a property of the answer and not of the question — the name is stated beside it.
  //
  // Which means the sentence keeps the server's order and does not put the cave whose page this
  // is first. The bearing beside it is measured from the first cave's end of the line to the
  // second's; naming the ends the other way round on half of all cave pages would print a
  // direction and a bearing that disagree by a hundred and eighty degrees, and a caver following
  // it would walk the wrong way.
  const fromName = data.caveAName;
  const toName = data.caveBName;

  // Which line each cave was measured by. A cave can hold several, and the figures are about one.
  const input = (of: ClosestApproachInput, cave: string | null) =>
    t(of.fromSurvey ? 'closestApproach.inputSurvey' : 'closestApproach.inputLine', {
      cave: cave ?? '—',
      line: of.lineWorkName ?? '—',
    });

  return (
    <div data-testid="closest-approach" style={{ marginTop: 16 }}>
      <Row gutter={[16, 16]}>
        <Col xs={12} sm={8} md={6}>
          <Statistic
            title={t('closestApproach.distance')}
            value={format(data.distanceM, 1)}
            suffix={t('closestApproach.unitMetres')}
          />
        </Col>
        <Col xs={12} sm={8} md={6}>
          <Statistic
            title={t('closestApproach.horizontal')}
            value={format(data.horizontalDistanceM, 1)}
            suffix={t('closestApproach.unitMetres')}
          />
        </Col>
        <Col xs={12} sm={8} md={6}>
          <Statistic
            title={t('closestApproach.vertical')}
            value={format(data.verticalDistanceM, 1)}
            suffix={t('closestApproach.unitMetres')}
          />
        </Col>
        <Col xs={12} sm={8} md={6}>
          <Statistic
            title={t('closestApproach.bearing')}
            value={format(data.bearingDegrees, 0)}
            suffix={t('closestApproach.unitDegrees')}
          />
        </Col>
      </Row>
      <Typography.Paragraph type="secondary" style={{ marginTop: 16, marginBottom: 0 }}>
        {t('closestApproach.between', { from: fromName ?? '—', to: toName ?? '—' })}
      </Typography.Paragraph>
      <Typography.Paragraph type="secondary" style={{ marginBottom: 0 }}>
        {t('closestApproach.horizontalIsOfTheSameLine')}
      </Typography.Paragraph>
      <Typography.Paragraph type="secondary" style={{ marginBottom: 0 }}>
        {t('closestApproach.drawnOnMap')}
      </Typography.Paragraph>
      {data.computedAt && data.inputs?.length === 2 && (
        <Typography.Paragraph
          type="secondary"
          data-testid="closest-approach-computed"
          style={{ marginBottom: 0 }}
        >
          {t('closestApproach.computed', {
            date: new Date(data.computedAt).toLocaleString(i18n.language),
            first: input(data.inputs[0], fromName),
            second: input(data.inputs[1], toName),
          })}
        </Typography.Paragraph>
      )}
    </div>
  );
}

/**
 * What the map and the scene draw, or nothing when there is no measurement to draw.
 *
 * Both ends and the distance come off one answer, so a drawn line and the figures beside it can
 * never be about different pairs. The length is worded here, where there is a translator, and
 * handed over already written: a renderer has no business deciding how a length is said, and a
 * second place that decided it would sooner or later disagree with the figure on the panel.
 */
function drawnLine(
  data: ReturnType<typeof useClosestApproach>['data'],
  unitMetres: string,
): ClosestApproachLine | null {
  if (!data || data.absence !== 'none' || !data.from || !data.to || data.distanceM == null) {
    return null;
  }
  return {
    caveAId: data.caveAId,
    caveBId: data.caveBId,
    from: data.from,
    to: data.to,
    label: `${format(data.distanceM, 1)} ${unitMetres}`,
  };
}

/** A figure to the stated number of places, or an em dash where there is not one. */
function format(value: number | null | undefined, places: number): string {
  return value == null ? '—' : value.toFixed(places);
}
