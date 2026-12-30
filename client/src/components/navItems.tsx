// SPDX-License-Identifier: AGPL-3.0-or-later
import {
  AimOutlined,
  ApartmentOutlined,
  ApiOutlined,
  AppstoreOutlined,
  AuditOutlined,
  BarChartOutlined,
  BlockOutlined,
  BoxPlotOutlined,
  HeatMapOutlined,
  BorderOuterOutlined,
  BuildOutlined,
  CalculatorOutlined,
  CalendarOutlined,
  CameraOutlined,
  CarOutlined,
  CheckSquareOutlined,
  CloudServerOutlined,
  CloudUploadOutlined,
  ClusterOutlined,
  CodeOutlined,
  CodeSandboxOutlined,
  CompassOutlined,
  ContactsOutlined,
  ControlOutlined,
  DashboardOutlined,
  DatabaseOutlined,
  EnvironmentOutlined,
  ExperimentOutlined,
  FieldTimeOutlined,
  FileTextOutlined,
  FileWordOutlined,
  FlagOutlined,
  FolderOutlined,
  GlobalOutlined,
  GoldOutlined,
  GroupOutlined,
  HddOutlined,
  HistoryOutlined,
  IdcardOutlined,
  ImportOutlined,
  LineChartOutlined,
  MobileOutlined,
  MonitorOutlined,
  PictureOutlined,
  NodeIndexOutlined,
  PieChartOutlined,
  RadarChartOutlined,
  ProfileOutlined,
  ReadOutlined,
  SafetyCertificateOutlined,
  ScanOutlined,
  ScheduleOutlined,
  SettingOutlined,
  ShareAltOutlined,
  SolutionOutlined,
  SyncOutlined,
  TagsOutlined,
  TeamOutlined,
  TableOutlined,
  ToolOutlined,
  UserOutlined,
} from '@ant-design/icons';
import type { ReactNode } from 'react';
import type { TFunction } from 'i18next';
import type { AccessDomainName } from '../api/hooks.ts';

/** A destination: its key is the route it navigates to, less the leading slash. */
export type NavLeaf = { key: string; icon: ReactNode; label: string };

/** A group of destinations. Not a destination itself — see the note on `GROUP_PREFIX`. */
export type NavGroup = NavLeaf & { children: NavLeaf[] };

export type NavEntry = NavLeaf | NavGroup;

/**
 * What marks a key as a group rather than a destination.
 *
 * antd fires no click for a submenu title, so this prefix is not what stops a group being
 * navigated to. It is what makes the distinction checkable: the rail's keys are routes, and a
 * test can only assert that by knowing which of them are not meant to be.
 */
export const GROUP_PREFIX = 'group:';

/** Everything the rail needs to know about what this caller may reach. */
export type NavGates = {
  can: (domain: AccessDomainName) => boolean;
  /** Authoring a taxonomy, which decides what every row under it may say. */
  taxonomyWrite: boolean;
  /** Having something of one's own to import, which is what the detection rules serve. */
  featureCreate: boolean;
  /** Recording trips, which is what reading a spreadsheet of them ends in. */
  tripLogCreate: boolean;
  /**
   * Whether this installation has a neighbouring photo library the caller may look through.
   *
   * Not a right of this application's own: who may reach those libraries is one installation-wide
   * setting the server answers, and an installation that runs none of these products has nothing
   * behind the page at all. Offered here only when both are true, because a rail entry leading to
   * a sentence saying there is nothing to see is a rail entry nobody wants twice.
   */
  photoLibrary: boolean;
  isFullAdmin: boolean;
  /**
   * Whether the test-data generator is offered: the caller is a full administrator and both halves
   * of its switch are on. The server states it whole, so the rail never offers a page that would
   * answer "not here".
   */
  testDataGenerator: boolean;
  /**
   * Whether this installation runs a git server of its own. Its page is a full administrator's,
   * and offered only where there is something behind it.
   */
  gitServer?: boolean;
};

export function isNavGroup(entry: NavEntry): entry is NavGroup {
  return 'children' in entry;
}

/**
 * The rail, grouped.
 *
 * Flat, this list had grown to thirty-one destinations — longer than the screen on a laptop,
 * and most of its length was configuration nobody opens twice a season sitting at the same
 * level as the map. Grouping trades one click for a rail that can be read at a glance, and the
 * pages that moved furthest out of reach are the ones that are also reachable from the feature
 * pages they govern.
 *
 * Built here rather than inline in the shell so the one thing that must hold of it — every
 * destination it can offer resolves to a route — can be asserted against the list itself. Read
 * off the rendered rail instead, that check silently stops covering whatever is collapsed.
 */
export function buildNavItems(t: TFunction, gates: NavGates): NavEntry[] {
  /**
   * A group, or nothing at all when the caller may reach none of its pages.
   *
   * The empty case is the point: several groups hold only rights-gated pages, and a submenu
   * whose children were all filtered away still renders — an arrow that opens on nothing,
   * offered to exactly the people who may not use it.
   */
  const group = (key: string, icon: ReactNode, label: string, children: NavLeaf[]): NavGroup[] =>
    children.length > 0 ? [{ key: `${GROUP_PREFIX}${key}`, icon, label, children }] : [];

  const libraryPages: NavLeaf[] = gates.can('documents')
    ? [
        // The gallery sits beside the map data rather than under the filing tree:
        // photographs are browsed, and paperwork is filed.
        { key: 'gallery', icon: <PictureOutlined />, label: t('nav.gallery') },
        { key: 'albums', icon: <AppstoreOutlined />, label: t('nav.albums') },
        { key: 'cabinets', icon: <FolderOutlined />, label: t('nav.cabinets') },
        // The record of what arrived together, and — for whoever may — the way
        // to import a directory the server can already reach.
        { key: 'uploads', icon: <CloudUploadOutlined />, label: t('nav.uploads') },
      ]
    : [];

  // Each administration destination follows its own domain — "admin" is not a rank any more,
  // just the pages a person's rights happen to include.
  const adminPages: NavLeaf[] = [
    // Uploads held back from accounts under review: a queue to work through, not a setting.
    ...(gates.can('uploadReview')
      ? [{ key: 'review', icon: <AuditOutlined />, label: t('nav.review') }]
      : []),
    ...(gates.can('audit')
      ? [{ key: 'admin/audit', icon: <HistoryOutlined />, label: t('nav.audit') }]
      : []),
    // The register of accounts: who can sign in, and letting somebody in or shutting them out.
    ...(gates.can('users')
      ? [{ key: 'admin/users', icon: <UserOutlined />, label: t('nav.users') }]
      : []),
    ...(gates.can('permissionGroups')
      ? [{
          key: 'admin/permission-groups',
          icon: <SafetyCertificateOutlined />,
          label: t('nav.permissionGroups'),
        }]
      : []),
    ...(gates.can('settings')
      ? [{ key: 'admin/messaging', icon: <SettingOutlined />, label: t('nav.messaging') }]
      : []),
    // The machines that render flybys for this server. Admitting one is configuring the
    // installation, so it goes with the settings.
    ...(gates.can('settings')
      ? [{ key: 'admin/render-nodes', icon: <CloudServerOutlined />, label: t('nav.renderNodes') }]
      : []),
    // The machines that compile linked repositories for this server: admitted the same way.
    ...(gates.can('settings')
      ? [{ key: 'admin/pipeline-workers', icon: <BuildOutlined />, label: t('nav.pipelineWorkers') }]
      : []),
    ...(gates.can('settings')
      ? [{
          key: 'admin/notification-health',
          icon: <MonitorOutlined />,
          label: t('nav.notificationHealth'),
        }]
      : []),
    // What fills the file store and what could be deleted. By rank, like the published trips:
    // the report names caves, files and owners across the whole installation without asking
    // what the reader may see, so the server answers it to full administrators only.
    ...(gates.isFullAdmin
      ? [{ key: 'admin/storage', icon: <HddOutlined />, label: t('nav.storage') }]
      : []),
    // Who did what, across the whole installation and without regard to what the reader may see:
    // the audit right, as for the change history, as the server answers it.
    ...(gates.can('audit')
      ? [{ key: 'admin/activity', icon: <FieldTimeOutlined />, label: t('nav.activityLog') }]
      : []),
    // The sweeps an operator runs after an upgrade. Seeing them and how their last runs went is
    // reading jobs; starting one is a right of its own, which the page asks for.
    ...(gates.can('jobs')
      ? [{ key: 'admin/maintenance', icon: <SyncOutlined />, label: t('nav.maintenance') }]
      : []),
    // How the queue and the repository builds stand. Reading it is reading jobs: it names no cave or
    // repository; the builds across every cave on it are a full administrator's, as the server answers.
    ...(gates.can('jobs')
      ? [{ key: 'admin/pipelines', icon: <ApartmentOutlined />, label: t('nav.pipelineQueue') }]
      : []),
    // The installation's own git server: what it holds and who it lets in, across every cave, so a
    // full administrator's, as the server answers it; and only where the installation runs one.
    ...(gates.isFullAdmin && gates.gitServer
      ? [{ key: 'admin/git-server', icon: <CodeOutlined />, label: t('nav.gitServer') }]
      : []),
    // The elevation surface is one installation-wide asset, not content anybody
    // owns, so the right to see the builds is held over the domain and read is
    // what the page needs — starting one is a separate right the page asks for.
    ...(gates.can('terrain')
      ? [{ key: 'admin/terrain', icon: <GlobalOutlined />, label: t('nav.terrain') }]
      : []),
    // By rank rather than by a domain, unlike its neighbours: the page lists every published
    // trip across every trip's own access rules and can take all of them back, and the server
    // answers it to full administrators only. Offered by a domain's right it would be a rail
    // entry leading most of its holders to a refusal.
    ...(gates.isFullAdmin
      ? [{ key: 'admin/published-trips', icon: <ShareAltOutlined />, label: t('nav.publishedTrips') }]
      : []),
    ...(gates.testDataGenerator
      ? [{ key: 'admin/test-data', icon: <ExperimentOutlined />, label: t('nav.testData') }]
      : []),
  ];

  // The vocabularies every other page reads its wording from. Gathered because they are edited
  // rarely and together, and because what each one governs is easier to say next to the others
  // than scattered down a flat rail.
  const configPages: NavLeaf[] = [
    ...(gates.can('featureSets')
      ? [{ key: 'admin/feature-sets', icon: <GroupOutlined />, label: t('nav.featureSets') }]
      : []),
    // Gated on write, not read: every account can read the taxonomies, so a read
    // check would offer this page to everyone. Authoring a kind's schema decides
    // what every document of that kind may say, which is administration.
    ...(gates.taxonomyWrite
      ? [
          { key: 'admin/document-types', icon: <ProfileOutlined />, label: t('nav.documentTypes') },
          // The same gate: a feature kind decides what every feature of it may be drawn as and
          // how a protected one is shown.
          { key: 'admin/feature-types', icon: <BlockOutlined />, label: t('nav.featureTypes') },
          // The same gate, for the same reason: what a trip purpose asks a report to
          // record decides what every trip under it may say.
          { key: 'admin/trip-types', icon: <CompassOutlined />, label: t('nav.tripTypes') },
          // And again for what somebody did on a trip: every roster row renders its job
          // from this list, so the wording here is what every trip reads by.
          { key: 'admin/participant-roles', icon: <IdcardOutlined />, label: t('nav.participantRoles') },
          // And for what somebody was at a camp as — its own list, because a job at base camp
          // is not a job underground, and the camp's roster renders every row from it.
          { key: 'admin/camp-roster-roles', icon: <SolutionOutlined />, label: t('nav.campRosterRoles') },
          // And once more for the layout a trip is written up in: a club's own layout
          // decides what every write-up it circulates says, and how.
          { key: 'admin/report-templates', icon: <FileWordOutlined />, label: t('nav.reportTemplates') },
        ]
      : []),
    ...(gates.isFullAdmin
      ? [{ key: 'admin/relation-types', icon: <ApartmentOutlined />, label: t('nav.relationTypes') }]
      : []),
    // Everyone with something to import has rules of their own to keep, so this is
    // not an administrator's page — only promoting a set to what a group or the
    // installation inherits is, and that is refused on the server.
    ...(gates.featureCreate
      ? [{ key: 'admin/term-rules', icon: <TagsOutlined />, label: t('nav.termRules') }]
      : []),
    ...(gates.can('messageTemplates')
      ? [{ key: 'admin/message-templates', icon: <FileTextOutlined />, label: t('nav.templates') }]
      : []),
  ];

  const navItems = [
    // The three ways of looking at everything at once stay at the top level, unwrapped: they are
    // what most sessions open with, and a click to reach the map is a click too many.
    { key: 'map', icon: <EnvironmentOutlined />, label: t('nav.map') },
    { key: 'map3d', icon: <CodeSandboxOutlined />, label: t('nav.map3d') },
    { key: 'dashboard', icon: <DashboardOutlined />, label: t('nav.dashboard') },
    // Beside the map rather than under the cadastre: this is a way of looking at the ground, not
    // a register of what is in it, and it is where most readers start a season.
    { key: 'work-areas', icon: <BorderOuterOutlined />, label: t('nav.workAreas') },
    ...group('cadastre', <ClusterOutlined />, t('nav.groups.cadastre'), [
      { key: 'caves', icon: <TableOutlined />, label: t('nav.caves') },
      { key: 'features', icon: <GoldOutlined />, label: t('nav.features') },
      { key: 'geodata', icon: <DatabaseOutlined />, label: t('nav.geodata') },
      // Reading somebody else's register of the same caves. Gated on the right to create
      // features because that is exactly what the server gates it on: the searches leave over
      // this installation's own key, against a small volunteer-run service, so an entry offered
      // to everyone would be an invitation to spend somebody else's capacity.
      ...(gates.featureCreate
        ? [{ key: 'catalogue/speologie', icon: <ApiOutlined />, label: t('nav.speologie') }]
        : []),
    ]),
    // What the register adds up to rather than what is in it. Beside the cadastre because it is
    // the same body of rows read a second way, and not gated on a right: every figure is counted
    // over what the reader may already read, so there is no separate permission to hold.
    ...group('statistics', <BarChartOutlined />, t('nav.groups.statistics'), [
      { key: 'statistics/distribution', icon: <BarChartOutlined />, label: t('nav.registryDistribution') },
      { key: 'statistics/correlation', icon: <LineChartOutlined />, label: t('nav.registryCorrelation') },
      { key: 'statistics/regions', icon: <PieChartOutlined />, label: t('nav.registryRegions') },
      { key: 'statistics/categories', icon: <BoxPlotOutlined />, label: t('nav.registryCategories') },
      { key: 'statistics/timeline', icon: <FieldTimeOutlined />, label: t('nav.registryTimeline') },
      { key: 'statistics/compare', icon: <RadarChartOutlined />, label: t('nav.registryCompare') },
      // Weighing evidence into a map of where caves may be. A model is saved workspace that every
      // signed-in reader may write; running one and reading its maps need the terrain right, which
      // the page itself says to a reader who lacks it.
      { key: 'cave-potential', icon: <HeatMapOutlined />, label: t('nav.cavePotential') },
      // Where surface water runs over an area. Everything on it needs the terrain right, which the
      // page says to a reader who lacks it.
      { key: 'terrain-flow', icon: <NodeIndexOutlined />, label: t('nav.terrainFlow') },
      // Looking for sinkholes and entrances in the elevation. Needs the terrain right too, which
      // the page says itself.
      { key: 'terrain-searches', icon: <ScanOutlined />, label: t('nav.terrainSearches') },
    ]),
    // The filing tree is readable by anyone who may read documents at all; what
    // is on a shelf is decided per document, not by hiding the shelf.
    ...group('library', <ReadOutlined />, t('nav.groups.library'), [
      ...libraryPages,
      // Beside this installation's own gallery, because it is the same gesture — looking through
      // pictures — and not filed under the map, because it is not one. Gated apart from the
      // documents right: what is on the other side is a separate product's archive, and reading
      // it is a different act from reading this installation's own.
      ...(gates.photoLibrary
        ? [{ key: 'photo-library', icon: <CameraOutlined />, label: t('nav.photoLibrary') }]
        : []),
    ]),
    ...group('activity', <FieldTimeOutlined />, t('nav.groups.activity'), [
      // Everything dated, read as one list. Not gated on a right: it spans two
      // families of row and the answer is narrowed to what each reader may open,
      // row by row, so there is no single domain that could decide the offer.
      { key: 'calendar', icon: <CalendarOutlined />, label: t('nav.calendar') },
      // The dated things a club runs that are not trips or camps. Not gated on a
      // right either: everybody may keep their own, and what a caller may read and
      // write is settled per row.
      { key: 'events', icon: <ScheduleOutlined />, label: t('nav.events') },
      { key: 'trip-logs', icon: <CarOutlined />, label: t('nav.trips') },
      // Reading a club's own spreadsheet of past trips into the archive. Gated on the right
      // to create trips, because that is what confirming the review does — the screen would
      // otherwise be an invitation to spend an afternoon on a review nobody may act on.
      ...(gates.tripLogCreate
        ? [{ key: 'trip-logs/import', icon: <ImportOutlined />, label: t('nav.tripImport') }]
        : []),
      // Reading a trip recorded on a phone into a tracked trip's position history. Gated on the
      // same right and for the same reason: the server refuses the whole review — the dry run
      // included — to anybody who may not record trips.
      ...(gates.tripLogCreate
        ? [
            {
              key: 'trip-logs/speleoloc-import',
              icon: <MobileOutlined />,
              label: t('nav.speleolocImport'),
            },
          ]
        : []),
      // The lists trips work through. Everybody may keep their own, so this is not
      // gated on a right: what a caller may read and write is settled per row.
      { key: 'checklists', icon: <CheckSquareOutlined />, label: t('nav.checklists') },
      { key: 'expeditions', icon: <FlagOutlined />, label: t('nav.expeditions') },
    ]),
    ...group('people', <ContactsOutlined />, t('nav.groups.people'), [
      { key: 'caving-groups', icon: <TeamOutlined />, label: t('nav.cavingGroups') },
      { key: 'cavers', icon: <UserOutlined />, label: t('nav.cavers') },
    ]),
    // Tools that are offered to everyone: the coordinate converter reads and writes nothing in the
    // register, and the relations graph shows only what the signed-in account may already read.
    ...group('tools', <CalculatorOutlined />, t('nav.groups.tools'), [
      { key: 'tools/coordinates', icon: <AimOutlined />, label: t('nav.coordinateConverter') },
      { key: 'graph', icon: <ClusterOutlined />, label: t('nav.graph') },
    ]),
    ...group('admin', <ControlOutlined />, t('nav.groups.admin'), adminPages),
    ...group('config', <ToolOutlined />, t('nav.groups.config'), configPages),
  ];

  return navItems;
}
