// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useMemo, useState } from 'react';
import {
  ArrowLeftOutlined,
  FilePdfOutlined,
  FileWordOutlined,
  PrinterOutlined,
  SaveOutlined,
} from '@ant-design/icons';
import {
  App,
  Alert,
  Descriptions,
  Divider,
  Empty,
  Flex,
  Select,
  Spin,
  Tooltip,
  Typography,
} from 'antd';
import Button from '../../components/Button.tsx';
import { ReadFailedLine } from '../../components/ReadFailedAlert.tsx';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';
import { Link, useParams } from 'react-router-dom';
import {
  hasAccessAction,
  parseAccessActions,
  useCan,
  useCapabilities,
  useCavers,
  useCavingGroups,
  useEffectiveAccess,
  useFileConfig,
  useKeepTripReport,
  usePhotos,
  useTripLog,
  useTripParticipantRoles,
  useReportTemplates,
  useTripTypes,
  type TripLogInfo,
  type TripParticipantRole,
} from '../../api/hooks.ts';
import TripCaveList from '../../components/trips/TripCaveList.tsx';
import TripCover from '../../components/trips/TripCover.tsx';
import TripStateTag from '../../components/trips/TripStateTag.tsx';
import { participantRoleLabel } from '../../components/trips/participantRoles.ts';
import { countPeople } from '../../components/trips/roster.ts';
import { formatTripDates, formatUndergroundTime, isMultiDay } from '../../components/trips/tripDates.ts';
import {
  TRIP_SECTIONS,
  tripSectionFieldLabel,
  writtenSectionRows,
  type TripSectionKey,
} from '../../components/trips/tripSectionFields.ts';
import { tripTypeLabelOf } from '../../components/trips/tripTypes.ts';
import {
  useTripReportDownload,
  type ReportDownloadOutcome,
} from '../../components/trips/useTripReportDownload.ts';
import { parsePropertiesSchema } from '../../components/typedProperties/propertiesSchema.ts';
import '../../components/trips/TripReport.css';
import { reportPdfRefusal, type ReportFormat } from '../../api/download.ts';
import TripGeometryField from '../../components/trips/TripGeometryField.tsx';
import TripRoleFields from './TripRoleFields.tsx';
import TripReadFailed from './TripReadFailed.tsx';
import { readFailureEndsPage } from '../../components/readFailure.ts';
import { formatPosition, shapeLabelKey, tripGeometrySummary } from '../../components/trips/tripGeometrySummary.ts';

/** How many photographs a write-up carries. The rest are one click away in the gallery. */
const PlateCount = 24;

/**
 * What a reader is told once a download has finished, by how it went.
 *
 * Only where the file differs from what the page showed. A document that arrived whole needs no
 * announcing — the file is the announcement — but one that arrived without its map, or with a
 * map on a bare ground, would otherwise be discovered by opening it and wondering.
 */
const DOWNLOAD_NOTICES: Partial<
  Record<ReportDownloadOutcome, { level: 'info' | 'warning'; key: string }>
> = {
  'with-map-no-background': { level: 'info', key: 'trips.report.map.withoutBackground' },
  'map-not-made': { level: 'warning', key: 'trips.report.map.notMade' },
  'map-refused': { level: 'warning', key: 'trips.report.map.refused' },
};

/** A drawn shape as this reader's language words it, or as it is stored when it has no wording. */
function shapeLabel(type: string, t: TFunction): string {
  const key = shapeLabelKey(type);
  return key ? t(key) : type;
}

/** A titled part of the document, kept whole across a page break. */
function Part({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <section className="trip-report-section" style={{ marginTop: 24 }}>
      <Typography.Title level={2} className="page-title-3" style={{ marginBottom: 8 }}>
        {title}
      </Typography.Title>
      {children}
    </section>
  );
}

/**
 * One person on the roster, written out in full.
 *
 * Nothing here is clipped or hidden behind a hover: the note is the reason somebody's hours read
 * the way they do, and a report is read on paper as often as on a screen, where a tooltip is not
 * a place a reader can reach.
 */
function personLine(
  person: TripLogInfo['participants'][number],
  roles: TripParticipantRole[] | undefined,
  t: TFunction,
): string {
  const role = roles?.find((r) => r.id === person.roleId);
  const named = role && role.code !== 'participant' && role.code !== 'proposer';
  // Wall-clock strings, shown to the minute and never through a date: they carry no zone.
  const times =
    person.entryTime || person.exitTime
      ? `${person.entryTime?.slice(0, 5) ?? '—'} – ${person.exitTime?.slice(0, 5) ?? '—'}`
      : null;
  return [
    person.name,
    named ? participantRoleLabel(role, t) : null,
    times,
    person.note,
  ]
    .filter(Boolean)
    .join(' · ');
}

/**
 * One trip, laid out as the document a club circulates.
 *
 * <p>
 * The same trip, from the same request the trip page makes, arranged to be read rather than
 * edited: what it was for and when, who was there, where it worked and what it did to what, what
 * it measured, what it left behind, and its pictures. Nothing is re-derived here — every rule
 * about who may see what has already been applied by the time this receives the trip, and a
 * second reading of the same rule on this side is how two surfaces come to disagree about who may
 * see what.
 * </p>
 * <p>
 * That is why this page asks no permission question of its own. The account of what went wrong is
 * withheld by the server from anybody who may not change the trip — it arrives as nothing at all
 * rather than as an empty object — so the report simply prints what it was given, and a reader
 * who was not given that account gets a report without that part rather than an empty heading
 * where it would have been.
 * </p>
 */
export default function TripReportPage() {
  const { t, i18n } = useTranslation();
  const coordinateFormat = useUiPrefsStore((s) => s.coordinateFormat);
  const coordinateSettings = useUiPrefsStore((s) => s.coordinateSettings);
  const { id } = useParams<{ id: string }>();
  const { data: trip, isPending, isError, error, refetch } = useTripLog(id);
  const { data: tripTypes } = useTripTypes();
  const { data: cavingGroups } = useCavingGroups();
  const { data: participantRoles } = useTripParticipantRoles();
  const { data: cavers } = useCavers();
  const { data: capabilities } = useCapabilities();
  const { data: templates } = useReportTemplates();
  // Per-object capabilities once they arrive; the domain check only bridges the first render.
  // It decides nothing — filing a document against the trip is refused by the server for anyone
  // who may not change it, whatever this page offers.
  const { data: effective } = useEffectiveAccess('tripLog', id);
  const domainFallback = useCan('tripLogs', 'write');
  const held = effective ? parseAccessActions(effective.actions) : null;
  const canKeep = held ? held.has('write') : domainFallback;
  const [templateId, setTemplateId] = useState<string | undefined>(undefined);
  const report = useTripReportDownload();
  // Whether a write-up can be had as a PDF is read from what the installation says about itself:
  // it runs the service that makes one, and that service is answering. Where not, the choice is
  // not offered: a button that can only be refused is worse than no button, and printing to PDF
  // is still on this page. Asked again when the page is opened, since a service comes and goes.
  const { data: fileConfig } = useFileConfig(30_000);
  const pdfOffered = fileConfig?.conversionAvailable === true;
  const keepReport = useKeepTripReport();
  const { message } = App.useApp();
  // The pictures come the way the gallery gets them, through the photographs request, which
  // answers with what this caller may read and nothing else.
  const mayReadPhotos = hasAccessAction(capabilities?.domains.documents, 'read');
  const photosQuery = usePhotos({ tripLogId: id, pageSize: PlateCount }, mayReadPhotos && !!id);

  // Printing has to leave the application's chrome behind, and the rules that do it are scoped to
  // this page rather than let loose over every screen that might one day be printed.
  useEffect(() => {
    document.body.classList.add('trip-report-page');
    return () => document.body.classList.remove('trip-report-page');
  }, []);

  const tripType = tripTypes?.find((row) => row.id === trip?.tripTypeId);
  const schemas = useMemo(
    () => ({
      fieldData: parsePropertiesSchema(tripType?.fieldDataSchema),
      logistics: parsePropertiesSchema(tripType?.logisticsSchema),
      safety: parsePropertiesSchema(tripType?.safetySchema),
    }),
    [tripType],
  );

  // A refused or failed read settles as an error with no trip, and without this the spinner below
  // would stay for good. The trip page draws the same answer, from the same component, so the
  // write-up of a trip that is gone says what the trip itself says.
  if (readFailureEndsPage(isError, trip, error)) {
    return <TripReadFailed error={error} onRetry={() => void refetch()} />;
  }

  if (isPending || !trip) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin size="large" />
      </Flex>
    );
  }

  const tripTypeLabel = tripTypeLabelOf(trip.tripTypeId, tripTypes, t);
  const organizingCavingGroup = cavingGroups?.find((g) => g.id === trip.organizingCavingGroupId);
  const dateText = formatTripDates(trip.tripDate, trip.tripDateEnd, i18n.resolvedLanguage);
  const timeText = formatUndergroundTime(
    trip.tripDate,
    trip.tripDateEnd,
    trip.entryTime,
    trip.exitTime,
  );
  const roster = [...trip.proposers, ...trip.participants];
  const measured = [
    { key: 'depthReachedM', value: trip.depthReachedM },
    { key: 'lengthSurveyedM', value: trip.lengthSurveyedM },
    { key: 'surveyStations', value: trip.surveyStations },
    { key: 'ropeMetres', value: trip.ropeMetres },
  ].filter((row) => row.value != null);
  const sketch = tripGeometrySummary(trip.geom);
  const meeting = tripGeometrySummary(trip.meetingGeom);
  const photos = photosQuery.data?.items ?? [];

  /**
   * Downloads the write-up in one format and tells the reader only what the file would not.
   *
   * A refusal that is about the PDF — the converter did not answer, or could not lay this one
   * out — is said in those words, because the remedy is on this page: the Word document.
   */
  const downloadAs = (format: ReportFormat) => {
    report
      .download(trip, templateId, format)
      .then((outcome) => {
        const notice = DOWNLOAD_NOTICES[outcome];
        if (notice) {
          void message[notice.level](t(notice.key));
        }
      })
      .catch(
        (error: unknown) =>
          void message.error(t(reportPdfRefusal(error) ?? 'trips.report.documentFailed')),
      );
  };

  /** The values a section actually holds, in the order its purpose declares them. */
  const written = (section: TripSectionKey) =>
    writtenSectionRows(trip[section], schemas[section], cavers, t);

  return (
    <div className="trip-report">
      <Flex
        className="trip-report-noprint"
        justify="space-between"
        align="center"
        gap={8}
        style={{ marginBottom: 16 }}
      >
        <Link to={`/trip-logs/${trip.id}`}>
          <Button icon={<ArrowLeftOutlined />}>{t('trips.report.backToTrip')}</Button>
        </Link>
        <Flex align="center" gap={8} wrap>
          {/* Offered only once a club has written a layout of its own: with nothing to choose
              between, a chooser is a control that can only be left alone. */}
          {(templates?.length ?? 0) > 0 && (
            <Select
              style={{ minWidth: 200 }}
              value={templateId}
              onChange={(value) => setTemplateId(value)}
              data-testid="trip-report-template"
              aria-label={t('trips.report.template')}
              options={[
                { value: undefined, label: t('trips.report.templateDefault') },
                ...(templates ?? []).map((row) => ({ value: row.id, label: row.name })),
              ]}
            />
          )}
          {/* The download takes a map of the trip with it, drawn here from what this page was
              given. Saving to the trip, beside it, deliberately does not: that copy is opened by
              every later reader of the trip, and the map shows what this one may see. */}
          <Button
            icon={<FileWordOutlined />}
            loading={report.downloadingFormat === 'docx'}
            disabled={report.downloading && report.downloadingFormat !== 'docx'}
            data-testid="trip-report-download"
            onClick={() => downloadAs('docx')}
          >
            {t('trips.report.download')}
          </Button>
          {/* The same document, map and all, laid out by the installation's converter. */}
          {pdfOffered && (
            <Button
              icon={<FilePdfOutlined />}
              loading={report.downloadingFormat === 'pdf'}
              disabled={report.downloading && report.downloadingFormat !== 'pdf'}
              data-testid="trip-report-download-pdf"
              onClick={() => downloadAs('pdf')}
            >
              {t('trips.report.downloadPdf')}
            </Button>
          )}
          {canKeep && (
            /* Said before the button rather than after it: what is filed against the trip is
               readable by everybody who may read the trip, so the server builds that copy for
               that audience — which is a narrower document than the one on this screen. */
            <Tooltip title={t('trips.report.keepAudience')}>
              <Button
                icon={<SaveOutlined />}
                loading={keepReport.isPending}
                data-testid="trip-report-keep"
                onClick={() => {
                  keepReport.mutate(
                    { id: trip.id, templateId },
                    {
                      onSuccess: () => void message.success(t('trips.report.kept')),
                      onError: () => void message.error(t('trips.report.documentFailed')),
                    },
                  );
                }}
              >
                {t('trips.report.keep')}
              </Button>
            </Tooltip>
          )}
          <Button
            type="primary"
            icon={<PrinterOutlined />}
            onClick={() => window.print()}
            data-testid="trip-report-print"
          >
            {t('trips.report.print')}
          </Button>
        </Flex>
      </Flex>

      <article data-testid="trip-report">
        <Typography.Title level={1} className="page-title-2" style={{ marginBottom: 4 }}>
          {trip.title}
        </Typography.Title>
        <Flex align="center" gap={8} wrap style={{ marginBottom: 16 }}>
          <Typography.Text type="secondary">
            {[tripTypeLabel, dateText, organizingCavingGroup?.name].filter(Boolean).join(' · ')}
          </Typography.Text>
          {/* Said on the document itself, because a draft printed and handed round is exactly how
              an unfinished write-up comes to be read as the club's record of the trip. */}
          {trip.state === 'draft' && <TripStateTag state={trip.state} />}
        </Flex>

        <TripCover tripId={trip.id} tripTitle={trip.title} />

        <Descriptions column={1} size="small" bordered style={{ marginTop: 16 }}>
          <Descriptions.Item label={isMultiDay(trip.tripDate, trip.tripDateEnd) ? t('trips.dates') : t('trips.date')}>
            {dateText}
          </Descriptions.Item>
          {timeText && <Descriptions.Item label={t('trips.duration')}>{timeText}</Descriptions.Item>}
          {trip.locationText && (
            <Descriptions.Item label={t('trips.location')}>{trip.locationText}</Descriptions.Item>
          )}
          {/* The caves this trip names, as the trip itself gives them: a cave this reader may not
              open, and a cave whose position they may not place, are both off that list already,
              and asking for one by another route is how either would come back. What was left off
              arrives as a number beside it, so the shortfall is stated rather than shown. */}
          {(trip.caveIds.length > 0 || trip.cavesWithheld > 0) && (
            <Descriptions.Item label={t('trips.caves')}>
              <TripCaveList caveIds={trip.caveIds} withheld={trip.cavesWithheld} />
            </Descriptions.Item>
          )}
          {trip.weatherConditions && (
            <Descriptions.Item label={t('trips.weather')}>{trip.weatherConditions}</Descriptions.Item>
          )}
          {trip.hadIncident && (
            <Descriptions.Item label={t('trips.incident')}>
              <span data-testid="trip-report-incident">{t('trips.hadIncidentYes')}</span>
            </Descriptions.Item>
          )}
          {trip.publishedAt && (
            <Descriptions.Item label={t('trips.publishedAt')}>
              {new Date(trip.publishedAt).toLocaleString(i18n.resolvedLanguage)}
            </Descriptions.Item>
          )}
        </Descriptions>

        {(trip.results || trip.description) && (
          <Part title={t('trips.report.account')}>
            {trip.description && (
              <Typography.Paragraph style={{ whiteSpace: 'pre-wrap' }}>
                {trip.description}
              </Typography.Paragraph>
            )}
            {trip.results && (
              <>
                <Typography.Text strong>{t('trips.results')}</Typography.Text>
                <Typography.Paragraph style={{ marginTop: 4, whiteSpace: 'pre-wrap' }}>
                  {trip.results}
                </Typography.Paragraph>
              </>
            )}
          </Part>
        )}

        {roster.length > 0 && (
          <Part title={t('trips.report.whoWasThere')}>
            {/* People, not rows: somebody who led the trip and surveyed it is two entries on the
                roster and one person underground. */}
            <Typography.Paragraph type="secondary" style={{ marginBottom: 4 }}>
              {t('trips.report.peopleCount', { count: countPeople(roster) })}
            </Typography.Paragraph>
            <ul style={{ margin: 0, paddingInlineStart: 20 }} data-testid="trip-report-roster">
              {roster.map((person) => (
                <li key={`${person.caverId}-${person.roleId}`}>
                  {personLine(person, participantRoles, t)}
                </li>
              ))}
            </ul>
          </Part>
        )}

        {trip.geom && (
          <Part title={t('trips.geometry')}>
            <div className="trip-report-map">
              <TripGeometryField value={trip.geom} readOnly height={280} approximate={trip.geomApproximate} />
            </div>
            {/* What the printer gets in its place. The position written down is the one the
                map above draws, approximate where that one is. */}
            {sketch && (
              <div className="trip-report-map-fallback" data-testid="trip-report-sketch">
                <Typography.Text>
                  {t(
                    sketch.positions === 1
                      ? 'trips.report.sketchPoint'
                      : 'trips.report.sketchShape',
                    {
                      shape: shapeLabel(sketch.type, t),
                      position: formatPosition(sketch.center, {
                        north: t('trips.report.north'),
                        south: t('trips.report.south'),
                        east: t('trips.report.east'),
                        west: t('trips.report.west'),
                      }, coordinateFormat, coordinateSettings),
                      count: sketch.positions,
                    },
                  )}
                </Typography.Text>
              </div>
            )}
            <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
              {t(trip.geomApproximate ? 'trips.pointApproximateDetail' : 'trips.geometryWarning')}
            </Typography.Paragraph>
          </Part>
        )}

        {/* Where the party gathers, beside where it went. The document this page mirrors prints
            both, and a write-up carrying the sketch but not the meeting point would leave whoever
            printed the plan before setting off without the one thing the party has to agree on.
            Its own warning, not the sketch's: a meeting point stands where people actually park,
            which can be a few hundred metres from an entrance this reader was never told the trip
            names. */}
        {trip.meetingGeom && (
          <Part title={t('trips.meetingGeometry')}>
            <div className="trip-report-map">
              <TripGeometryField
                value={trip.meetingGeom}
                readOnly
                height={280}
                testId="trip-meeting-geometry"
                warningTitle={t('trips.meetingGeometryWarning')}
                warningDetail={t('trips.meetingGeometryWarningDetail')}
                approximate={trip.meetingGeomApproximate}
              />
            </div>
            {/* What the printer gets in its place, for the same reason the sketch has one: paper
                carries no map tiles, and a position written down is what a driver can read. */}
            {meeting && (
              <div className="trip-report-map-fallback" data-testid="trip-report-meeting">
                <Typography.Text>
                  {t(
                    meeting.positions === 1
                      ? 'trips.report.meetingPoint'
                      : 'trips.report.meetingShape',
                    {
                      shape: shapeLabel(meeting.type, t),
                      position: formatPosition(meeting.center, {
                        north: t('trips.report.north'),
                        south: t('trips.report.south'),
                        east: t('trips.report.east'),
                        west: t('trips.report.west'),
                      }, coordinateFormat, coordinateSettings),
                      count: meeting.positions,
                    },
                  )}
                </Typography.Text>
              </div>
            )}
            <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
              {t(trip.meetingGeomApproximate ? 'trips.pointApproximateDetail' : 'trips.meetingGeometryWarning')}
            </Typography.Paragraph>
          </Part>
        )}

        {/* What the trip did to what it names — the same reading of the links list the trip page
            draws, with nothing on it to write with. */}
        <div className="trip-report-section">
          <TripRoleFields tripId={trip.id} tripTitle={trip.title} canEdit={false} readOnly />
        </div>

        {measured.length > 0 && (
          <Part title={t('trips.sections.measured')}>
            <Descriptions column={1} size="small" bordered>
              {measured.map((row) => (
                <Descriptions.Item key={row.key} label={t(`trips.${row.key}`)}>
                  {row.key === 'surveyStations'
                    ? row.value
                    : t('trips.metres', { value: row.value })}
                </Descriptions.Item>
              ))}
            </Descriptions>
          </Part>
        )}

        {TRIP_SECTIONS.map((section) => {
          // The account of what went wrong arrives as nothing at all for a reader who may not
          // change the trip — not as an empty object — so this prints no heading for it rather
          // than an empty one, which on a circulated document would read as "nothing happened".
          if (section === 'safety' && trip.safety === null) {
            return null;
          }
          const rows = written(section);
          if (rows.length === 0) {
            return null;
          }
          return (
            <Part key={section} title={t(`trips.sections.${section}`)}>
              <Descriptions column={1} size="small" bordered data-testid={`trip-report-${section}`}>
                {rows.map((row) => (
                  <Descriptions.Item key={row.field.key} label={tripSectionFieldLabel(row.field, t)}>
                    {row.text}
                  </Descriptions.Item>
                ))}
              </Descriptions>
            </Part>
          );
        })}

        {mayReadPhotos && (
          <Part title={t('trips.gallery')}>
            {photosQuery.isError && photosQuery.data === undefined ? (
              <ReadFailedLine
                error={photosQuery.error}
                onRetry={photosQuery.refetch}
                text={t('trips.photographsUnread')}
                testId="trip-report-photographs-unread"
              />
            ) : photosQuery.isPending ? (
              <Spin />
            ) : photos.length === 0 ? (
              <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('trips.noPhotographs')} />
            ) : (
              <>
                {/* Two people printing the same report get two sets of pictures, and the document
                    says so rather than letting the difference read as a fault. */}
                <Typography.Paragraph type="secondary">
                  {t('trips.galleryVisibleToYou')}
                </Typography.Paragraph>
                <div className="trip-report-plates" data-testid="trip-report-plates">
                  {photos.map((photo) => (
                    <figure key={photo.documentId} className="trip-report-plate">
                      {/* The rendering, never the stored file: a caller who may see the trip is
                          not thereby entitled to the original, which carries where it was taken. */}
                      {photo.thumbnailUrl && (
                        <img src={photo.thumbnailUrl} alt={photo.credit.caption ?? photo.title} />
                      )}
                      <figcaption>
                        <Typography.Text type="secondary" className="hint-text">
                          {[photo.credit.caption ?? photo.title, photo.credit.photographerName]
                            .filter(Boolean)
                            .join(' — ')}
                        </Typography.Text>
                      </figcaption>
                    </figure>
                  ))}
                </div>
              </>
            )}
          </Part>
        )}

        <Divider />
        <Alert
          className="trip-report-noprint"
          type="info"
          showIcon
          title={t('trips.report.audienceNotice')}
        />
      </article>
    </div>
  );
}
