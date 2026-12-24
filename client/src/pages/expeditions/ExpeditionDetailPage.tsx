// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import {
  DeleteOutlined,
  EditOutlined,
  FileTextOutlined,
  LockOutlined,
  ShareAltOutlined,
} from '@ant-design/icons';
import {
  Alert,
  App,
  Card,
  Descriptions,
  Flex,
  Select,
  Spin,
  Tabs,
  Tag,
  Typography,
} from 'antd';
import Button from '../../components/Button.tsx';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import PageHeader from '../../components/PageHeader.tsx';
import PageMoreMenu, { type PageMoreAction } from '../../components/PageMoreMenu.tsx';
import { isConcurrencyConflict } from '../../api/client.ts';
import { versionReadWith } from '../../api/readingVersion.ts';
import { expeditionProblemKey } from './expeditionProblems.ts';
import { useTranslation } from 'react-i18next';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import {
  parseAccessActions,
  useCan,
  useCavingGroups,
  useDeleteExpedition,
  useEffectiveAccess,
  useExpedition,
  useUpdateExpedition,
  type ExpeditionInfo,
  type ExpeditionWrite,
} from '../../api/hooks.ts';
import HistoryPanel, { type HistoryRestore } from '../../components/history/HistoryPanel.tsx';
import { applyRestore } from '../../components/history/historyModel.ts';
import PermissionsModal from '../../components/permissions/PermissionsModal.tsx';
import LinksSection from '../../components/reslinks/LinksSection.tsx';
import TagChips from '../../components/tags/TagChips.tsx';
// The camp shares the trips' lifecycle vocabulary and their date convention — an absent end
// means "it did not run on past its first day" on both — so the badge and the range are read by
// the same code rather than by a second copy that could drift from it.
import TripStateTag from '../../components/trips/TripStateTag.tsx';
import { formatTripDates, isMultiDay } from '../../components/trips/tripDates.ts';
import { readFailureEndsPage } from '../../components/readFailure.ts';
import ExpeditionFilesTab from './ExpeditionFilesTab.tsx';
import ExpeditionReadFailed from './ExpeditionReadFailed.tsx';
import ExpeditionFormModal from './ExpeditionFormModal.tsx';
import ExpeditionLeadsTab from './ExpeditionLeadsTab.tsx';
import ExpeditionMapTab from './ExpeditionMapTab.tsx';
import ExpeditionPhotosTab from './ExpeditionPhotosTab.tsx';
import ExpeditionRosterTab from './ExpeditionRosterTab.tsx';
import ExpeditionSharingModal from './ExpeditionSharingModal.tsx';
import ExpeditionStateControl from './ExpeditionStateControl.tsx';
import ExpeditionTripsTab from './ExpeditionTripsTab.tsx';
import ExpeditionWatchTab from './ExpeditionWatchTab.tsx';

/**
 * The tab keys this page answers to, in the order they are offered. The first is the page's own
 * address and is never written into the URL; every other one is, so a tab can be linked to and
 * survives a reload. Adding a section to the camp is one more entry here and one more component —
 * nothing else about the page has to move.
 */
const TAB_KEYS = ['trips', 'watch', 'map', 'leads', 'roster', 'photos', 'files', 'history'] as const;
type TabKey = (typeof TAB_KEYS)[number];
const DEFAULT_TAB: TabKey = 'trips';
/** Each section's name, for its tab and for the picker a phone gets in place of the strip. */
const TAB_LABELS: Record<TabKey, string> = {
  trips: 'expeditions.tabTrips',
  watch: 'expeditions.tabWatch',
  map: 'expeditions.tabMap',
  leads: 'expeditions.tabLeads',
  roster: 'expeditions.tabRoster',
  photos: 'expeditions.tabPhotos',
  files: 'expeditions.tabFiles',
  history: 'expeditions.tabHistory',
};

/**
 * What an edit of the camp can set, by the names its history records them under. Its state is not
 * among them: that moves through its own control, which is where the legal moves are checked.
 */
const RESTORABLE = [
  'Name',
  'Description',
  'PublicNote',
  'StartDate',
  'EndDate',
  'Geom',
  'CavingGroupId',
  'Visibility',
] as const;

/** The camp as it stands, as the write that would leave it unchanged. */
const writeOf = (camp: ExpeditionInfo): ExpeditionWrite => ({
  name: camp.name,
  description: camp.description ?? null,
  publicNote: camp.publicNote ?? null,
  startDate: camp.startDate,
  endDate: camp.endDate ?? null,
  geom: camp.geom ?? null,
  cavingGroupId: camp.cavingGroupId ?? null,
  visibility: camp.visibility,
});

const isTabKey = (value: string | null): value is TabKey =>
  value !== null && (TAB_KEYS as readonly string[]).includes(value);

/**
 * One camp: what it is, and the sections that hang off it.
 *
 * A camp the caller may not read and a camp that does not exist are the same answer here, on
 * purpose — the server spells both of them `expedition.not_found`, because an address that
 * answered differently for the two would be an address anybody could probe for the existence of a
 * camp they are not admitted to. So this page never says "you may not read this": it says the
 * camp is not there, which is all it has been told.
 */
export default function ExpeditionDetailPage() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const { message, modal } = App.useApp();
  const { id } = useParams<{ id: string }>();
  const [searchParams, setSearchParams] = useSearchParams();
  const isMobile = useIsMobile();
  const { data: camp, isPending, isError, error, refetch } = useExpedition(id);
  const { data: cavingGroups } = useCavingGroups();
  // Per-object capabilities once the answer arrives; the coarse domain-level check only bridges
  // the first render (the server enforces regardless).
  const { data: effective } = useEffectiveAccess('expedition', id);
  const domainFallback = useCan('expeditions', 'write');
  const held = effective ? parseAccessActions(effective.actions) : null;
  const deleteCamp = useDeleteExpedition();
  const updateCamp = useUpdateExpedition();
  const [editing, setEditing] = useState(false);
  const [permissionsOpen, setPermissionsOpen] = useState(false);
  const [sharingOpen, setSharingOpen] = useState(false);

  // An unrecognised key in the address falls back to the page's own tab rather than leaving antd
  // with an activeKey matching no pane, which renders the page with nothing under the tab strip.
  const requested = searchParams.get('tab');
  const activeTab: TabKey = isTabKey(requested) ? requested : DEFAULT_TAB;

  // A settled refusal, or a failure with no camp in hand, ends the page; a failed re-read of a camp
  // already on screen keeps it, and says so below.
  if (readFailureEndsPage(isError, camp, error)) {
    return <ExpeditionReadFailed error={error} onRetry={() => void refetch()} />;
  }

  if (isPending || !camp) {
    return (
      <Flex align="center" justify="center" style={{ height: '100%' }}>
        <Spin size="large" />
      </Flex>
    );
  }

  const canEdit = held ? held.has('write') : domainFallback;
  const canDelete = held ? held.has('delete') : domainFallback;
  // Naming who may read a camp is its own right, held by the person who made it and by anybody
  // they hand it to — not implied by being able to edit it.
  const canManagePermissions = held ? held.has('managePermissions') : domainFallback;
  const organizingCavingGroup = cavingGroups?.find((group) => group.id === camp.cavingGroupId);
  const spansDays = isMultiDay(camp.startDate, camp.endDate);
  const dateText = formatTripDates(camp.startDate, camp.endDate, i18n.resolvedLanguage);

  const onDelete = async () => {
    try {
      await deleteCamp.mutateAsync({ id: camp.id, ifMatch: versionReadWith(camp) });
      message.success(t('common.deleted'));
      void navigate('/expeditions');
    } catch (error) {
      // A stale version is worded once, by the application's conflict warning; a message of this
      // page's own beside it would contradict it.
      if (!isConcurrencyConflict(error)) {
        message.error(t(expeditionProblemKey(error, 'common.deleteFailed')));
      }
    }
  };

  const moreActions: PageMoreAction[] = [
    // The write-up as a document rather than a page of tabs, for anybody who may read the camp:
    // circulating one is not an act of editing it.
    {
      key: 'report',
      icon: <FileTextOutlined />,
      label: t('expeditions.report.open'),
      to: `/expeditions/${camp.id}/report`,
      testId: 'expedition-open-report',
    },
    // Who may read this camp, narrowed person by person — and, through the camp's own sharing,
    // the trips it gathers. Sharing takes the same right as the camp's own permissions: the camp
    // is where a person asks, each trip is what answers.
    ...(canManagePermissions
      ? [
          {
            key: 'permissions',
            icon: <LockOutlined />,
            label: t('permissions.button'),
            onClick: () => setPermissionsOpen(true),
            testId: 'expedition-permissions',
          },
          {
            key: 'share',
            icon: <ShareAltOutlined />,
            label: t('expeditions.sharing.button'),
            onClick: () => setSharingOpen(true),
            testId: 'expedition-share',
          },
        ]
      : []),
  ];
  const removeAction: PageMoreAction | undefined = canDelete
    ? {
        key: 'delete',
        icon: <DeleteOutlined />,
        label: t('features.delete'),
        testId: 'expedition-delete',
        onClick: () =>
          modal.confirm({
            title: t('expeditions.deleteConfirm'),
            okText: t('features.delete'),
            okButtonProps: { danger: true },
            onOk: () => onDelete(),
          }),
      }
    : undefined;

  return (
    <div style={{ padding: 24, maxWidth: 1000 }}>
      <PageHeader
        style={{ marginBottom: 12 }}
        title={camp.name}
        titleTestId="expedition-name"
        after={<TripStateTag state={camp.state} />}
        actions={
          <>
            {/* The stage as one control, with announcing beside it as a button of its own, then
                Edit: the actions an organiser reaches for. Everything else is under More. */}
            {(canEdit || canDelete) && (
              <>
                <ExpeditionStateControl
                  expeditionId={camp.id}
                  state={camp.state}
                  visibility={camp.visibility}
                  canEdit={canEdit}
                />
                {canEdit && (
                  <Button
                    icon={<EditOutlined />}
                    onClick={() => setEditing(true)}
                    data-testid="expedition-edit"
                  >
                    {t('expeditions.edit')}
                  </Button>
                )}
              </>
            )}
            <PageMoreMenu testId="expedition-more" actions={moreActions} remove={removeAction} />
          </>
        }
      />

      {isError && (
        <Alert
          type="warning"
          showIcon
          title={t('common.refreshFailed')}
          style={{ marginBottom: 12 }}
          data-testid="expedition-refresh-failed"
          action={
            <Button size="small" onClick={() => void refetch()}>
              {t('common.retry')}
            </Button>
          }
        />
      )}

      {/* Said in words as well as shown as a badge, and only to somebody who could act on it.
          A draft is not hidden from anyone its visibility admits — being unfinished is not a
          permission — so the organiser is told plainly that the camp has not been announced. */}
      {camp.state === 'draft' && canEdit && (
        <Alert
          type="info"
          showIcon
          title={t('expeditions.draftNotice')}
          style={{ marginBottom: 12 }}
          data-testid="expedition-draft-notice"
        />
      )}

      <Card size="small">
        <Descriptions column={1} size="small">
          <Descriptions.Item label={spansDays ? t('expeditions.dates') : t('expeditions.date')}>
            <span data-testid="expedition-dates">{dateText}</span>
          </Descriptions.Item>
          {organizingCavingGroup && (
            <Descriptions.Item label={t('expeditions.cavingGroup')}>
              {organizingCavingGroup.name}
            </Descriptions.Item>
          )}
          <Descriptions.Item label={t('features.visibility')}>
            <Tag>{t(`caves.visibilityValues.${camp.visibility}`)}</Tag>
          </Descriptions.Item>
          <Descriptions.Item label={t('tags.title')}>
            <TagChips entityType="expedition" entityId={camp.id} canEdit={canEdit} />
          </Descriptions.Item>
        </Descriptions>
        {camp.description && (
          <>
            <Typography.Text strong>{t('features.description')}</Typography.Text>
            <Typography.Paragraph style={{ marginTop: 4, whiteSpace: 'pre-wrap' }}>
              {camp.description}
            </Typography.Paragraph>
          </>
        )}
        {/* Shown here under its own name, so whoever keeps the camp can see what its published
            trips are saying to strangers without opening the editor to find out. */}
        {camp.publicNote && (
          <>
            <Typography.Text strong>{t('expeditions.publicNote')}</Typography.Text>
            <Typography.Paragraph style={{ marginTop: 4, whiteSpace: 'pre-wrap' }} data-testid="expedition-public-note">
              {camp.publicNote}
            </Typography.Paragraph>
          </>
        )}
      </Card>

      {/* Everything else the camp is tied to — the partner club, the permit, the write-up filed
          somewhere else. Kept beside the camp's own facts rather than inside a tab: a link is how
          a reader leaves this page, and burying it costs the reader the reason they came. */}
      <LinksSection entityType="expedition" entityId={camp.id} canAdd entityTitle={camp.name} />

      <Tabs
        // The tab is in the address, so a section of a camp is a place somebody can link to and
        // one that survives a reload. Switching replaces rather than pushes, matching the one
        // other tab set in this application that is addressable: the back button leaves the camp
        // instead of walking back through the tabs the reader opened on the way.
        activeKey={activeTab}
        onChange={(key) =>
          setSearchParams(key === DEFAULT_TAB ? {} : { tab: key }, { replace: true })
        }
        // Eight sections do not fit a phone's width, and the strip the library falls back to there
        // scrolls under a finger with no sign that it holds more: Photos, Files and History were
        // found only by somebody who thought to swipe. A picker names every one of them.
        renderTabBar={
          isMobile
            ? () => (
                <Select
                  value={activeTab}
                  onChange={(key: TabKey) =>
                    setSearchParams(key === DEFAULT_TAB ? {} : { tab: key }, { replace: true })
                  }
                  options={TAB_KEYS.map((key) => ({ value: key, label: t(TAB_LABELS[key]) }))}
                  aria-label={t('expeditions.tabPicker')}
                  style={{ width: '100%', marginBottom: 12 }}
                  data-testid="expedition-tab-picker"
                />
              )
            : undefined
        }
        items={[
          {
            key: 'trips',
            label: t(TAB_LABELS.trips),
            children: <ExpeditionTripsTab expeditionId={camp.id} />,
          },
          {
            key: 'watch',
            label: t(TAB_LABELS.watch),
            // Directly after the trips it counts, and told when it is the pane on screen for a
            // reason of its own: it asks the server again every half minute while a party is
            // underground, and a pane that stays mounted behind another must not go on asking.
            children: <ExpeditionWatchTab expeditionId={camp.id} active={activeTab === 'watch'} />,
          },
          {
            key: 'map',
            label: t(TAB_LABELS.map),
            // The map is told when its pane is the one on screen. A map built against a
            // container that is not being shown measures nothing and draws a blank tile grid
            // which never repairs itself, and the strip keeps a pane mounted once it has been
            // opened — so being mounted is not the same question as being visible, and this is
            // the answer to the second one.
            children: <ExpeditionMapTab expeditionId={camp.id} active={activeTab === 'map'} />,
          },
          {
            key: 'leads',
            label: t(TAB_LABELS.leads),
            children: <ExpeditionLeadsTab expeditionId={camp.id} />,
          },
          {
            key: 'roster',
            label: t(TAB_LABELS.roster),
            // Keeping the roster takes the right to write the camp and nothing of its own, so
            // the tab is told the one answer this page already holds about that — and, with it,
            // the camp's days, which a new stay starts out as.
            children: (
              <ExpeditionRosterTab
                expeditionId={camp.id}
                editable={
                  canEdit ? { startDate: camp.startDate, endDate: camp.endDate } : undefined
                }
              />
            ),
          },
          {
            key: 'photos',
            label: t(TAB_LABELS.photos),
            children: <ExpeditionPhotosTab expeditionId={camp.id} />,
          },
          {
            key: 'files',
            label: t(TAB_LABELS.files),
            children: (
              <ExpeditionFilesTab
                expeditionId={camp.id}
                expeditionName={camp.name}
                canEdit={canEdit}
              />
            ),
          },
          {
            key: 'history',
            label: t(TAB_LABELS.history),
            children: (
              <HistoryPanel
                entityType="expedition"
                entityId={camp.id}
                variant="bare"
                restore={
                  canEdit
                    ? ({
                        entityType: 'Expedition',
                        properties: RESTORABLE,
                        // The version of the camp on screen, whose other fields the write carries
                        // along: one somebody else has changed since is refused, not overwritten.
                        onRestore: async (event, props) => {
                          await updateCamp.mutateAsync({
                            id: camp.id,
                            body: applyRestore(writeOf(camp), event.changes, props),
                            ifMatch: versionReadWith(camp),
                          });
                        },
                      } satisfies HistoryRestore)
                    : undefined
                }
              />
            ),
          },
        ]}
      />

      {canEdit && (
        <ExpeditionFormModal open={editing} camp={camp} onClose={() => setEditing(false)} />
      )}
      {canManagePermissions && (
        <>
          <PermissionsModal
            entityType="expedition"
            entityId={camp.id}
            open={permissionsOpen}
            onClose={() => setPermissionsOpen(false)}
          />
          <ExpeditionSharingModal
            expeditionId={camp.id}
            open={sharingOpen}
            onClose={() => setSharingOpen(false)}
          />
        </>
      )}
    </div>
  );
}
