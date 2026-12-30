// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { DeleteOutlined, EllipsisOutlined, PlusOutlined } from '@ant-design/icons';
import {
  Alert,
  App,
  DatePicker,
  Flex,
  Form,
  Grid,
  Input,
  InputNumber,
  Modal,
  Select,
  TimePicker,
  Typography,
} from 'antd';
import Button from '../../components/Button.tsx';
import { KEEP_OPEN_ON_OUTSIDE_CLICK, useDiscardGuard, useFormEdits } from '../../components/useDiscardGuard.ts';
import dayjs, { type Dayjs } from 'dayjs';
import { useTranslation } from 'react-i18next';
import { ApiError, isConcurrencyConflict } from '../../api/client.ts';
import { versionReadWith } from '../../api/readingVersion.ts';
import {
  useCreateDoor,
  useCreateTripLog,
  useCreateTripPlan,
  useTripParticipantRoles,
  useTripPlanDefault,
  useTripTypes,
  useUpdateTripLog,
  type TripLogInfo,
  type TripLogWrite,
  type TripParticipantRole,
} from '../../api/hooks.ts';
import CavingGroupPicker from '../../components/cavingGroups/CavingGroupPicker.tsx';
import { participantRoleLabel } from '../../components/trips/participantRoles.ts';
import CaverNameField from '../../components/cavers/CaverNameField.tsx';
import { caverReference, type CaverReferenceRow } from '../../components/trips/roster.ts';
import { tripDateEndForWrite } from '../../components/trips/tripDates.ts';
import { tripTypeLabel } from '../../components/trips/tripTypes.ts';
import TripGeometryField from '../../components/trips/TripGeometryField.tsx';
import type { TripGeometry } from '../../components/trips/tripGeometry.ts';
import FieldsNeedAttention from '../../components/FieldsNeedAttention.tsx';
import { useFieldsNeedingAttention } from '../../components/useFieldsNeedingAttention.ts';
import FoldedHint from '../../components/FoldedHint.tsx';

const { RangePicker } = DatePicker;

/**
 * Which of the two creation doors a new trip goes through. The trip is the same afterwards; what
 * differs is the audience it gets when the author names none — private for a report written up
 * after the event, the author's caving group for a plan, because a proposal only its author can
 * read is a proposal to nobody.
 */
export type TripCreationIntent = 'report' | 'plan';

/**
 * What a new trip starts filled in with when it is made from something that already says it — a
 * session of a survey. Everything but the cave is an ordinary field the author may change; the cave
 * is listed on the trip when it is saved, since this form has no field for caves.
 */
export interface TripDraft {
  title: string;
  /** The day, `YYYY-MM-DD`; null leaves the dates for the author to choose. */
  date: string | null;
  people: { id: string; label: string }[];
  caveId: string;
  /** Said above the fields: where the values came from and what was left out. */
  note?: ReactNode;
}

interface TripFormModalProps {
  open: boolean;
  trip: TripLogInfo | null; // null → create
  /**
   * Read only when creating. An existing trip is saved through its own route whatever it was
   * created as, so the intent means nothing beside a `trip`.
   */
  intent?: TripCreationIntent;
  /** Read only when creating, when the form opens. */
  draft?: TripDraft;
  onClose: (savedId?: string) => void;
}

interface FormValues {
  title: string;
  tripTypeId?: number | null;
  // Always a range: a single-day trip picks the same day twice, and the equal end is dropped on write.
  dates: [Dayjs, Dayjs | null];
  entryTime?: Dayjs | null;
  exitTime?: Dayjs | null;
  locationText?: string;
  organizingCavingGroupId?: string;
  description?: string;
  results?: string;
  weather?: string;
  geom?: TripGeometry | null;
  meetingGeom?: TripGeometry | null;
  participants: RosterRow[];
  proposers: RosterRow[];
  visibility: TripLogInfo['visibility'];
  // The caving group a new trip belongs to. Held only when the author has to choose one — see
  // `mustBind` in the form; an existing trip's group is carried through, never edited here.
  cavingGroupId?: string;
  maxParticipants?: number | null;
}

/**
 * A row of the roster as this form holds it. Only the name is drawn until somebody asks for
 * more; the job the person did, their own hours and the note against them ride along whether
 * they are on screen or not, because a write replaces the whole roster — a form that dropped
 * what it never displayed would retype the trip's leader as an ordinary attendee and throw away
 * the hours somebody recorded, for the sake of a corrected title.
 */
interface RosterRow {
  /** Who the row names, held as the shared name box holds it. */
  person: CaverReferenceRow;
  roleId?: number | null;
  entryTime?: string | null;
  exitTime?: string | null;
  note?: string | null;
}

// Who each row names is decided by the one rule that decides it everywhere a person can be
// edited beside the text naming them, rather than restated here; the server matches a bare name
// against the roster or adds them to it. A row typed in names no job, and the server reads that
// as simply having been there.
const toParticipants = (rows: RosterRow[]) =>
  rows
    .filter((row) => row.person.name.trim().length > 0)
    .map((row) => ({
      ...caverReference(row.person),
      roleId: row.roleId ?? null,
      entryTime: row.entryTime ?? null,
      exitTime: row.exitTime ?? null,
      note: row.note ?? null,
    }));

const toRosterRow = (person: TripLogInfo['participants'][number]): RosterRow => ({
  person: { caverId: person.caverId, loadedName: person.name, name: person.name },
  roleId: person.roleId,
  entryTime: person.entryTime,
  exitTime: person.exitTime,
  note: person.note,
});

// Server times are wall-clock "HH:mm:ss"; parse via an ISO instant so no dayjs parse plugin is needed.
const parseTime = (value: string | null | undefined): Dayjs | null =>
  value ? dayjs(`1970-01-01T${value}`) : null;

/**
 * A Form.List of people, shared by the participants and proposers fields. Each row says who
 * through the same name box a camp's roster uses: a person chosen from the directory, or a typed
 * name, which the server matches against the directory or adds to it on save.
 *
 * A row is one field, because most rows are a name and nothing else and recording an ordinary
 * trip must not get slower for the sake of the ones that are not. What else a row can say — the
 * job the person did, the hours they were down if they differ from the party's, a note — opens
 * on request, one row at a time, and stays out of the way of the rest.
 *
 * `roles` is absent for the proposers column: proposing is what that column means, so a role
 * picker there could only contradict the heading above it.
 */
function RosterField({
  name,
  addLabel,
  placeholder,
  roles,
}: {
  name: string;
  addLabel: string;
  placeholder: string;
  roles?: TripParticipantRole[];
}) {
  const { t } = useTranslation();
  // Which rows have been opened, by the list's own stable key rather than by index: removing a
  // row above renumbers the ones below it, and an index would leave the wrong row open.
  const [opened, setOpened] = useState<number[]>([]);
  const toggle = (key: number) =>
    setOpened((keys) => (keys.includes(key) ? keys.filter((k) => k !== key) : [...keys, key]));

  return (
    <Form.List name={name}>
      {(fields, { add, remove }) => (
        <Flex vertical gap={8}>
          {fields.map((field) => (
            <Flex key={field.key} vertical gap={4}>
              <Flex gap={8}>
                {/* The box takes what the row's two buttons leave, whatever is written under it. */}
                <div style={{ flex: 1, minWidth: 0 }}>
                  <Form.Item
                    name={[field.name, 'person']}
                    noStyle
                    rules={[
                      {
                        // The value is the person and not the text, and is there from the moment
                        // the row is, so "required" would pass an empty box.
                        validator: (_, value?: CaverReferenceRow) =>
                          value && value.name.trim().length > 0
                            ? Promise.resolve()
                            : Promise.reject(new Error(t('trips.participantRequired'))),
                      },
                    ]}
                  >
                    <CaverNameField placeholder={placeholder} />
                  </Form.Item>
                </div>
                <Button
                  icon={<EllipsisOutlined />}
                  title={t('trips.participantDetails')}
                  aria-label={t('trips.participantDetails')}
                  aria-expanded={opened.includes(field.key)}
                  onClick={() => toggle(field.key)}
                />
                <Button
                  icon={<DeleteOutlined />}
                  title={t('trips.removeParticipant')}
                  aria-label={t('trips.removeParticipant')}
                  onClick={() => remove(field.name)}
                />
              </Flex>
              {opened.includes(field.key) && (
                <Flex vertical gap={8} style={{ paddingInlineStart: 8 }} data-testid="roster-row-details">
                  {roles && (
                    <Form.Item name={[field.name, 'roleId']} noStyle>
                      <Select
                        allowClear
                        size="small"
                        placeholder={t('trips.participantRole')}
                        options={roles.map((role) => ({
                          value: role.id,
                          label: participantRoleLabel(role, t),
                        }))}
                      />
                    </Form.Item>
                  )}
                  <Flex gap={8}>
                    {/* The store keeps a wall-clock string, the picker wants an instant: the
                        conversion lives here so the roster's rows read the same whether they
                        were loaded from the trip or typed on this screen. */}
                    <Form.Item
                      name={[field.name, 'entryTime']}
                      noStyle
                      getValueProps={(value: string | null) => ({ value: parseTime(value) })}
                      normalize={(value: Dayjs | null) => (value ? value.format('HH:mm:ss') : null)}
                    >
                      <TimePicker
                        style={{ flex: 1 }}
                        size="small"
                        format="HH:mm"
                        minuteStep={5}
                        placeholder={t('trips.entryTime')}
                      />
                    </Form.Item>
                    <Form.Item
                      name={[field.name, 'exitTime']}
                      noStyle
                      getValueProps={(value: string | null) => ({ value: parseTime(value) })}
                      normalize={(value: Dayjs | null) => (value ? value.format('HH:mm:ss') : null)}
                    >
                      <TimePicker
                        style={{ flex: 1 }}
                        size="small"
                        format="HH:mm"
                        minuteStep={5}
                        placeholder={t('trips.exitTime')}
                      />
                    </Form.Item>
                  </Flex>
                  <Form.Item name={[field.name, 'note']} noStyle>
                    <Input size="small" placeholder={t('trips.participantNote')} maxLength={500} />
                  </Form.Item>
                  <Typography.Text type="secondary" className="hint-text">
                    {t('trips.participantTimesHint')}
                  </Typography.Text>
                </Flex>
              )}
            </Flex>
          ))}
          <Button icon={<PlusOutlined />} onClick={() => add({ person: { name: '' } })} block>
            {addLabel}
          </Button>
        </Flex>
      )}
    </Form.List>
  );
}

/**
 * Trip editor. Attachments, incl. the completed report document, are managed on the
 * trip detail page (the entity must exist before files can be attached).
 */
export default function TripFormModal({ open, trip, intent = 'report', draft, onClose }: TripFormModalProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<FormValues>();
  // Below antd's `sm` (576px) two fields side by side leave each too narrow to read its own value,
  // so every paired row becomes one column there. Only an explicit false counts: on the first
  // render the breakpoint is not known yet, and guessing "phone" would flash the column on desktop.
  const oneColumn = Grid.useBreakpoint().sm === false;
  const pairedRow = { vertical: oneColumn, gap: oneColumn ? 0 : 12 } as const;
  const attention = useFieldsNeedingAttention(form);
  const requestDiscard = useDiscardGuard();
  const edits = useFormEdits(open);
  const createTrip = useCreateTripLog();
  const createPlan = useCreateTripPlan();
  const updateTrip = useUpdateTripLog();
  const planning = trip === null && intent === 'plan';

  // Where this caller may record a trip at all. Most people who reach this form hold the right
  // over trips as such, and for them nothing here changes: a new trip belongs to no caving group
  // unless the plan door's own rule gives it one. But a right can also reach somebody only
  // through their caving group — a club's own rules let its members record the club's trips and
  // nothing wider — and the server accepts a trip from them only when it is bound to such a
  // group. Left unbound, as this form used to send every report, it is refused. So for that
  // caller a new trip always names its group: the one they have, or the one they choose from
  // exactly the groups the server said it would accept, and never a group it would refuse.
  // Read only when creating; an existing trip keeps the group it has.
  const door = useCreateDoor('tripLogs');
  const mustBind = trip === null && !door.unbound && door.cavingGroups.length > 0;
  const onlyGroup = mustBind && door.cavingGroups.length === 1 ? door.cavingGroups[0] : null;
  const choosesGroup = mustBind && onlyGroup === null;

  // Who would read this plan if the author says nothing about it — asked so the form can name
  // that audience rather than recite the rule, and asked only while a plan is being written.
  // Not asked for somebody who must bind the trip: the answer describes a request that names no
  // audience, and theirs always names one.
  const { data: planDefault } = useTripPlanDefault(open && planning && !mustBind);

  // The map inside the form can only be built once the dialog's open transition has put the
  // content in the document — a map built against a container with no size renders nothing.
  const [shown, setShown] = useState(false);
  const { data: tripTypes } = useTripTypes();
  const { data: participantRoles } = useTripParticipantRoles();
  // Proposing is a column of its own here, and the server reads a proposer row out of that
  // column. Offering the role again beside a name in the attendees column would let a row
  // contradict the heading above it and then move to the other column on the next read.
  const attendeeRoles = (participantRoles ?? []).filter((role) => role.code !== 'proposer');

  // The version of the trip the fields were filled from. The fields are filled once, when the
  // form opens, but the page underneath goes on re-reading the trip — on a return to the browser
  // tab, after anything that refreshes trips — and every read files a newer version for the next
  // save to carry. A save that carried that one would tell the server this form had seen a change
  // it never showed, and the roster and times somebody else saved meanwhile would be written back
  // to what they were with nobody told. So the save names the version taken here, and takes it
  // from the copy the fields came from: the newest version filed for the trip's address can
  // already be ahead of that copy, and with an older roster it would pass for the newer one.
  const openedAtVersion = useRef<string | undefined>(undefined);

  useEffect(() => {
    if (open) {
      openedAtVersion.current = trip ? versionReadWith(trip) : undefined;
      form.resetFields();
      if (trip) {
        form.setFieldsValue({
          title: trip.title,
          tripTypeId: trip.tripTypeId ?? undefined,
          dates: [dayjs(trip.tripDate), dayjs(trip.tripDateEnd ?? trip.tripDate)],
          entryTime: parseTime(trip.entryTime),
          exitTime: parseTime(trip.exitTime),
          locationText: trip.locationText ?? undefined,
          organizingCavingGroupId: trip.organizingCavingGroupId ?? undefined,
          description: trip.description ?? undefined,
          results: trip.results ?? undefined,
          weather: trip.weatherConditions ?? undefined,
          geom: trip.geom ?? null,
          meetingGeom: trip.meetingGeom ?? null,
          participants: trip.participants.map(toRosterRow),
          proposers: trip.proposers.map(toRosterRow),
          visibility: trip.visibility,
          maxParticipants: trip.maxParticipants ?? undefined,
        });
      } else {
        form.setFieldsValue({
          title: draft?.title,
          // Today, both ends: a trip logged without touching the date control is a day trip today,
          // and the field is a range, so a bare day would leave it failing its own required rule.
          // A draft that knows no day leaves the field empty instead: today would be a wrong
          // answer that looks like one somebody gave.
          dates: draft ? (draft.date ? [dayjs(draft.date), dayjs(draft.date)] : undefined) : [dayjs(), dayjs()],
          geom: null,
          meetingGeom: null,
          participants: (draft?.people ?? []).map((person) => ({
            person: { caverId: person.id, loadedName: person.label, name: person.label },
          })),
          proposers: [],
          // What the door assumes: private for a report. A plan's default is the server's
          // answer, and it is written in below as soon as it arrives.
          //
          // A trip that must belong to a caving group starts the same way on the report door —
          // private is the narrowest audience there is, and the server accepts it for a bound
          // trip — and on the plan door starts shared with that group, which is what a plan is
          // for and is exactly what the server's own rule gives a planner who is in one group.
          visibility: planning
            ? mustBind
              ? 'cavingGroup'
              : (planDefault?.visibility ?? 'private')
            : 'private',
        });
      }
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- reinitialize only when the modal opens
  }, [open]);

  // The default audience usually lands after the form has opened. It is written into the control
  // only while nobody has touched it, so an answer arriving mid-edit cannot take back a choice.
  useEffect(() => {
    if (open && planning && !mustBind && planDefault && !form.isFieldTouched('visibility')) {
      form.setFieldsValue({ visibility: planDefault.visibility });
    }
  }, [open, planning, mustBind, planDefault, form]);

  const onOk = async () => {
    let values: FormValues;
    try {
      values = await form.validateFields();
    } catch (refusal) {
      // The refusal is taken rather than left to travel: a rejection nobody answered is reported
      // as a fault by the observers watching for them, and pressing OK a moment too early is not
      // a defect. Every failure is drawn against its own field — a missing title, a caving group
      // not yet chosen — but in this long dialog that field can be screens above the button, so
      // the reader is taken to it and told beside the button how many need attention.
      attention.onValidateRefused(refusal);
      return;
    }
    // Validation answers with the fields it validated, and a roster row carries more than the
    // one field the form draws for it — the job, the times, the note. Read those from the form's
    // own store, or every save would send back a row stripped of everything that was not on
    // screen, and the write replaces the whole roster with what it is sent.
    const stored = form.getFieldsValue(true) as FormValues;
    const [start, end] = values.dates;
    const tripDate = start.format('YYYY-MM-DD');
    // On the plan door an audience the author did not choose is sent as no audience at all, so
    // the server's own rule — the one home of the plan default — supplies both the audience and
    // the group it binds to. The same goes for a choice that merely restates the default: a
    // stated "caving group" is honoured as sent, and this form has no group picker to say which
    // group, so stating it here would be an audience with no group behind it. Only a different
    // choice is a stated one. A report's audience is always stated, as it always was.
    //
    // And so is the audience of a trip that must belong to a caving group, on either door: the
    // group is stated, so the audience is stated with it and the two travel as the one answer
    // they are. Leaving both out there would hand the decision to a rule that binds a plan only
    // for somebody in exactly one group, and binds a report for nobody.
    const leavesTheDefault =
      planning &&
      !mustBind &&
      (!form.isFieldTouched('visibility') ||
        (planDefault !== undefined && values.visibility === planDefault.visibility));
    const owningGroupId = mustBind ? (onlyGroup?.id ?? values.cavingGroupId ?? null) : null;
    const body: TripLogWrite = {
      title: values.title.trim(),
      tripTypeId: values.tripTypeId ?? null,
      tripDate,
      tripDateEnd: tripDateEndForWrite(tripDate, end ? end.format('YYYY-MM-DD') : null),
      entryTime: values.entryTime ? values.entryTime.format('HH:mm:ss') : null,
      exitTime: values.exitTime ? values.exitTime.format('HH:mm:ss') : null,
      description: values.description?.trim() || null,
      results: values.results?.trim() || null,
      weatherConditions: values.weather?.trim() || null,
      locationText: values.locationText?.trim() || null,
      organizingCavingGroupId: values.organizingCavingGroupId ?? null,
      geom: values.geom ?? null,
      meetingGeom: values.meetingGeom ?? null,
      // Not a cleared list — no list at all. Which caves the trip is about is recorded on its
      // page, role by role, and this form must not be able to undo that by saving a title. A new
      // trip made from something about one cave lists that cave.
      caveIds: !trip && draft ? [draft.caveId] : null,
      participants: toParticipants(stored.participants),
      proposers: toParticipants(stored.proposers),
      // An existing trip keeps the group it has; this form does not move a trip between groups.
      // A new one belongs to none, unless its author may only record trips for a group.
      cavingGroupId: trip ? (trip.cavingGroupId ?? null) : owningGroupId,
      visibility: leavesTheDefault ? null : values.visibility,
      // Carried through untouched. This form does not offer the measured facts, and a write
      // sets every one of them, so sending blanks here would unmeasure a trip whose title
      // somebody corrected — and sending false would quietly say nothing went wrong on a trip
      // where something did.
      depthReachedM: trip?.depthReachedM ?? null,
      lengthSurveyedM: trip?.lengthSurveyedM ?? null,
      surveyStations: trip?.surveyStations ?? null,
      ropeMetres: trip?.ropeMetres ?? null,
      hadIncident: trip?.hadIncident ?? false,
      // Not three cleared sections — no sections at all, the same reading `caveIds` above gets.
      // What a trip found, needed and learned is recorded in its own sections on the trip's
      // page, and a form that never showed them must not be able to empty them by saving a
      // title. Echoing the stored objects back instead would look equivalent and is not: it
      // would re-measure each of them against the purpose's schema as it now stands, so
      // correcting a title on an old report could fail on a section nobody opened.
      fieldData: null,
      logistics: null,
      safety: null,
      // How many the trip has room for, as this form now reads it. Empty is a trip with no
      // limit, which is a real answer and not a missing one — so it is sent as an explicit
      // absence, and clearing the box really does take the limit off.
      maxParticipants: values.maxParticipants ?? null,
    };

    try {
      const saved = trip
        ? await updateTrip.mutateAsync({ id: trip.id, body, ifMatch: openedAtVersion.current })
        : planning
          ? await createPlan.mutateAsync(body)
          : await createTrip.mutateAsync(body);
      message.success(t('common.saved'));
      onClose(saved.id);
    } catch (error) {
      // One refusal is worded, because it is the one the form itself walks people into: the two
      // lists are sent back as the whole roster, so a row removed here — or never loaded, on a
      // form opened before somebody was added — takes that person off the trip. While the trip's
      // tracking is running and has reports about them the server refuses, and "could not be
      // saved" would leave whoever is coordinating to guess which of a page of fields was wrong.
      //
      // A second is worded because nobody did anything wrong: two people saved who is on this
      // trip in the same moment, and the later of the two was refused whole. Said as a warning
      // rather than an error, and with what to do — the form still holds the roster as it was
      // before the other save, so saving it again unread would undo what the other person did.
      const code = error instanceof ApiError ? error.code : undefined;
      if (isConcurrencyConflict(error)) {
        // Saved against a version somebody else has moved past: the application's conflict
        // warning words it, and a "save failed" beside it would contradict it. The form stays
        // open with what was typed in it.
      } else if (code === 'trip_log.concurrent_roster_write') {
        message.warning({ content: t('trips.rosterChangedMeanwhile'), duration: 8 });
      } else {
        message.error(
          code === 'trip_log.participant_tracked'
            ? t('trips.participantTracked')
            : t('common.saveFailed'),
        );
      }
    }
  };

  // Where the pre-selected audience came from, said beside the control in words. The group is
  // named rather than called "your group": a plan shared with a club the author had forgotten
  // they were in is not what they thought they were doing.
  //
  // For a plan that must belong to a caving group the sentence is the same one, about the group
  // the plan is bound to: named when there is one, and described as the group being chosen just
  // below when there are several.
  const audienceNote = !planning
    ? null
    : mustBind
      ? onlyGroup
        ? t('trips.plan.audienceFromGroup', { group: onlyGroup.name })
        : t('trips.plan.audienceFromChosenGroup')
      : planDefault
        ? planDefault.visibility === 'cavingGroup'
          ? t('trips.plan.audienceFromGroup', { group: planDefault.cavingGroupName ?? '' })
          : t('trips.plan.audiencePrivate')
        : null;

  return (
    <Modal
      title={trip ? t('trips.edit') : planning ? t('trips.plan.new') : t('trips.new')}
      open={open}
      onCancel={() => requestDiscard(edits.edited, () => onClose())}
      onOk={() => void onOk()}
      okText={trip ? t('common.save') : planning ? t('trips.plan.save') : t('common.create')}
      confirmLoading={createTrip.isPending || createPlan.isPending || updateTrip.isPending}
      width={720}
      mask={KEEP_OPEN_ON_OUTSIDE_CLICK}
      destroyOnHidden
      afterOpenChange={setShown}
      footer={(buttons) => (
        <Flex gap={8} justify="end" align="center" wrap>
          <FieldsNeedAttention count={attention.count} />
          {buttons}
        </Flex>
      )}
    >
      <Form<FormValues>
        form={form}
        layout="vertical"
        onValuesChange={edits.onValuesChange}
        onFieldsChange={attention.onFieldsChange}
      >
        {!trip && draft?.note}
        <Form.Item name="title" label={t('trips.titleField')} rules={[{ required: true }]}>
          <Input maxLength={255} />
        </Form.Item>
        <Flex {...pairedRow}>
          <Form.Item name="tripTypeId" label={t('trips.type')} style={{ flex: 1 }}>
            <Select
              allowClear
              placeholder={t('trips.type')}
              options={(tripTypes ?? []).map((type) => ({
                value: type.id,
                label: tripTypeLabel(type, t),
              }))}
            />
          </Form.Item>
          {/* Wider than its neighbours: two dates and a separator do not fit an equal third. */}
          <Form.Item name="dates" label={t('trips.dates')} rules={[{ required: true }]} style={{ flex: 2 }}>
            <RangePicker style={{ width: '100%' }} allowClear={false} />
          </Form.Item>
          <Form.Item
            name="visibility"
            label={t('features.visibility')}
            rules={[{ required: true }]}
            style={{ flex: 1 }}
            extra={audienceNote && <FoldedHint className="hint-text" data-testid="trip-plan-audience">{audienceNote}</FoldedHint>}
          >
            <Select
              options={(['private', 'cavingGroup', 'authenticated', 'public'] as const).map((v) => ({
                value: v,
                label: t(`caves.visibilityValues.${v}`),
              }))}
            />
          </Form.Item>
        </Flex>
        {/* Which caving group a new trip belongs to, said or asked only for somebody whose right
            to record trips reaches through their groups and no further. With one group there is
            nothing to choose, so the form says what will happen and names the group. With
            several it asks, and offers exactly the groups the server said it would accept —
            nothing is guessed between them, for the reason a plan's audience is not: they carry
            no order, and a guess would file the trip under a club with nothing to do with it.
            Either way it also says what belonging means, because the visibility control beside
            it cannot: a group's own rules decide what its members may do with the group's trips,
            so "private" here does not keep the group out. */}
        {onlyGroup && (
          <Alert
            type="info"
            showIcon
            style={{ marginBottom: 16 }}
            data-testid="trip-owning-group"
            title={t('trips.owningGroup.only', { group: onlyGroup.name })}
            description={t('trips.owningGroup.meaning')}
          />
        )}
        {choosesGroup && (
          <Form.Item
            name="cavingGroupId"
            label={t('trips.owningGroup.label')}
            rules={[{ required: true, message: t('trips.owningGroup.required') }]}
            extra={`${t('trips.owningGroup.several')} ${t('trips.owningGroup.meaning')}`}
          >
            <Select
              data-testid="trip-owning-group-choice"
              placeholder={t('trips.owningGroup.placeholder')}
              options={door.cavingGroups.map((group) => ({ value: group.id, label: group.name }))}
            />
          </Form.Item>
        )}
        <Flex {...pairedRow}>
          <Form.Item name="entryTime" label={t('trips.entryTime')} style={{ flex: 1 }}>
            <TimePicker style={{ width: '100%' }} format="HH:mm" minuteStep={5} />
          </Form.Item>
          <Form.Item name="exitTime" label={t('trips.exitTime')} style={{ flex: 1 }}>
            <TimePicker style={{ width: '100%' }} format="HH:mm" minuteStep={5} />
          </Form.Item>
          {/* How many places the trip has. Left empty for a trip that turns nobody away; a
              number is what makes the people past it a waiting list rather than a refusal —
              nobody is ever refused here, they stand in the order they answered in. */}
          <Form.Item
            name="maxParticipants"
            label={t('trips.maxParticipants')}
            tooltip={t('trips.maxParticipantsHelp')}
            style={{ flex: 1 }}
          >
            <InputNumber min={1} precision={0} style={{ width: '100%' }} data-testid="trip-max-participants" />
          </Form.Item>
        </Flex>
        <Flex {...pairedRow}>
          <Form.Item name="locationText" label={t('trips.location')} style={{ flex: 1 }}>
            <Input maxLength={300} />
          </Form.Item>
          <Form.Item
            name="organizingCavingGroupId"
            label={t('trips.organizingCavingGroup')}
            style={{ flex: 1 }}
          >
            <CavingGroupPicker files />
          </Form.Item>
        </Flex>
        {/* Where the trip went is recorded on the trip's page, role by role, so that what it
            did there is recorded with it. A plain list of caves here as well would be a second
            way to say the same thing, saying less, and the two would have to be kept in step by
            whoever happened to remember. This form leaves the caves alone entirely — it sends no
            list at all, which is what tells the server not to touch them. */}
        <Flex {...pairedRow} align={oneColumn ? undefined : 'start'}>
          <Form.Item label={t('trips.participants')} style={{ flex: 1 }}>
            <RosterField
              name="participants"
              addLabel={t('trips.addParticipant')}
              placeholder={t('trips.participantName')}
              roles={attendeeRoles}
            />
          </Form.Item>
          <Form.Item label={t('trips.proposers')} style={{ flex: 1 }}>
            <RosterField
              name="proposers"
              addLabel={t('trips.addProposer')}
              placeholder={t('trips.proposerName')}
            />
          </Form.Item>
        </Flex>
        <Form.Item name="results" label={t('trips.results')}>
          <Input.TextArea rows={3} maxLength={10000} />
        </Form.Item>
        <Form.Item name="weather" label={t('trips.weather')}>
          <Input maxLength={300} />
        </Form.Item>
        <Form.Item name="description" label={t('features.description')}>
          <Input.TextArea rows={4} maxLength={10000} />
        </Form.Item>
        <Form.Item name="geom" label={t('trips.geometry')}>
          <TripGeometryField active={shown} height={260} approximate={trip?.geomApproximate} />
        </Form.Item>
        {/* Where the party gathers, drawn by the same control as the sketch above and carrying the
            same warning, because it is disclosed on the same terms: everybody who may read the
            trip is told it exactly. A club that draws the approach as well draws it here too —
            one shape, so there is no rule about which of two to believe. */}
        <Form.Item
          name="meetingGeom"
          label={t('trips.meetingGeometry')}
          tooltip={t('trips.meetingGeometryHint')}
        >
          <TripGeometryField
            active={shown}
            height={260}
            testId="trip-meeting-geometry"
            warningTitle={t('trips.meetingGeometryWarning')}
            warningDetail={t('trips.meetingGeometryWarningDetail')}
            approximate={trip?.meetingGeomApproximate}
          />
        </Form.Item>
      </Form>
    </Modal>
  );
}
