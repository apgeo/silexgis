// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, App, Checkbox, Flex, Modal, Spin, Typography } from 'antd';
import { lazy, Suspense, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useActOnPipelineDataSession,
  usePipelineDataSessionNewTrip,
  type NewTripDraft,
  type SurveySession,
} from '../../../api/hooks/pipelineData.ts';
import { pipelineDataRequestErrorText } from '../pipelineDataProblems.ts';

// The trip form brings the map's drawing tools with it, which a cave's page should not load for a
// button most readers never press.
const TripFormModal = lazy(() => import('../../../pages/trips/TripFormModal.tsx'));

/**
 * A new trip from a survey session: the ordinary form, filled in with the session's day, the cave
 * and the people bound to its names. Nothing exists until the person saves the form; then the trip
 * is recorded as any other is, and the session bound to it as "find the trip" binds one.
 *
 * Several open sessions of one day are usually one trip, so they are offered together first, and
 * so is the fact that a trip of that day lists the cave already. A name of the survey nobody is
 * bound to is said above the form and never becomes a person.
 */
export default function NewTripFromSession({
  projectId,
  session,
  onClose,
}: {
  projectId: string;
  session: SurveySession;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: draft, error } = usePipelineDataSessionNewTrip(projectId, session.id);
  const act = useActOnPipelineDataSession(projectId);
  const [ticked, setTicked] = useState<string[] | null>(null);
  const [settled, setSettled] = useState(false);

  if (!draft) {
    return (
      <Modal open title={t('pipelineData.newTrip.title')} footer={null} onCancel={onClose}>
        {error ? <Alert type="error" showIcon title={pipelineDataRequestErrorText(error, t)} /> : <Spin />}
      </Modal>
    );
  }

  const chosen = ticked ?? draft.sessions.map((each) => each.id);
  const nothingToAsk = draft.sessions.length === 1 && draft.tripsThatDay === 0;

  if (!settled && !nothingToAsk) {
    return (
      <Modal
        open
        title={t('pipelineData.newTrip.title')}
        okText={t('pipelineData.newTrip.next')}
        okButtonProps={{ disabled: chosen.length === 0 }}
        onOk={() => setSettled(true)}
        onCancel={onClose}
      >
        {draft.tripsThatDay > 0 && (
          <Alert
            type="warning"
            showIcon
            style={{ marginBottom: 12 }}
            title={t('pipelineData.newTrip.tripsThatDay', { count: draft.tripsThatDay })}
          />
        )}
        {draft.sessions.length > 1 && (
          <>
            <Typography.Paragraph>{t('pipelineData.newTrip.sameDay', { date: draft.date })}</Typography.Paragraph>
            <Checkbox.Group value={chosen} onChange={(values) => setTicked(values)}>
              <Flex vertical gap={8}>
                {draft.sessions.map((each) => (
                  <Checkbox key={each.id} value={each.id}>
                    {sessionLabel(each, t('pipelineData.sessions.wholeProject'))}
                  </Checkbox>
                ))}
              </Flex>
            </Checkbox.Group>
          </>
        )}
      </Modal>
    );
  }

  const sessions = draft.sessions.filter((each) => chosen.includes(each.id));

  /** Binds every session of the trip; what could not be bound is said, the trip staying as it was saved. */
  const bindTo = async (tripLogId: string) => {
    let left = 0;
    for (const each of sessions) {
      try {
        await act.mutateAsync({ sessionId: each.id, act: { action: 'bind', tripLogId } });
      } catch {
        left += 1;
      }
    }
    if (left > 0) {
      void message.warning({ content: t('pipelineData.newTrip.notBound', { count: left }), duration: 8 });
    }
    onClose();
  };

  return (
    <Suspense fallback={null}>
      <TripFormModal
        open
        trip={null}
        draft={{
          title: draft.titleMayNameCave && draft.cave.name
            ? t('pipelineData.newTrip.tripTitle', { cave: draft.cave.name })
            : t('pipelineData.newTrip.tripTitlePlain'),
          date: draft.date ?? null,
          people: peopleOf(sessions),
          caveId: draft.cave.id,
          note: <DraftNote draft={draft} sessions={sessions} />,
        }}
        onClose={(savedId) => {
          if (savedId) {
            void bindTo(savedId);
          } else {
            onClose();
          }
        }}
      />
    </Suspense>
  );
}

type DraftSession = NewTripDraft['sessions'][number];

/** A session in one line: its survey, its own title and its length. */
function sessionLabel(session: DraftSession, wholeProject: string): string {
  const survey = session.surveyTitle ?? (session.surveyPath || wholeProject);
  const length = session.lengthM == null ? null : `${Number(session.lengthM).toFixed(1)} m`;
  return [survey, session.title, length].filter(Boolean).join(' · ');
}

/** Everybody bound to a name of these sessions, each once. */
function peopleOf(sessions: DraftSession[]) {
  return [...new Map(sessions.flatMap((session) => session.people).map((person) => [person.id, person])).values()];
}

/** Above the form: what filled it in, what saving does, and the names that filled nobody in. */
function DraftNote({ draft, sessions }: { draft: NewTripDraft; sessions: DraftSession[] }) {
  const { t } = useTranslation();
  const names = [...new Set(sessions.flatMap((session) => session.notFilledIn))];
  return (
    <Alert
      type="info"
      showIcon
      style={{ marginBottom: 16 }}
      data-testid="new-trip-from-survey"
      title={t('pipelineData.newTrip.filledIn', { count: sessions.length })}
      description={
        <Flex vertical gap={4}>
          <span>{t('pipelineData.newTrip.caveListed', { cave: draft.cave.name ?? '' })}</span>
          {draft.date == null && <span>{t('pipelineData.newTrip.noDay')}</span>}
          {names.length > 0 && <span>{t('pipelineData.newTrip.notFilledIn', { names: names.join(', ') })}</span>}
        </Flex>
      }
    />
  );
}
