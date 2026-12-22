// SPDX-License-Identifier: AGPL-3.0-or-later
import {
  FilterOutlined,
  LogoutOutlined,
  MenuFoldOutlined,
  MenuOutlined,
  SettingOutlined,
  UserOutlined,
} from '@ant-design/icons';
import { useEffect, useState } from 'react';
import { Avatar, Dropdown, Flex, Layout, Menu, Select, Typography, theme } from 'antd';
import Button from './Button.tsx';
import { useTranslation } from 'react-i18next';
import { useLanguageChoice } from '../i18n/languageChoice.ts';
import { Outlet, useLocation, useNavigate } from 'react-router-dom';
import {
  hasAccessAction,
  useCapabilities,
  useMe,
  useGitServerShown,
  usePhotoLibraries,
  type AccessDomainName,
} from '../api/hooks.ts';
import { useAuth } from '../auth/auth.tsx';
import ErrorBoundary from './ErrorBoundary.tsx';
import NotificationBell from './NotificationBell.tsx';
import HeldReportsSentinel from './trips/HeldReportsSentinel.tsx';
import WelcomeDialog from './WelcomeDialog.tsx';
import AccountPrefsGate from './AccountPrefsGate.tsx';
import { signOutOfThisBrowser } from '../auth/signOut.ts';
import { useIsFullAdmin } from './reslinks/permissions.ts';
import { useIsMobile } from '../hooks/useIsMobile.ts';
import { buildNavItems, isNavGroup } from './navItems.tsx';
import { sectionFor } from './navSections.ts';
import { MAP_CANVAS_ID } from './mapCanvasId.ts';

/**
 * Application shell: slim header + collapsible icon sidebar (off-canvas on phones) — drawn once
 * this browser's account preferences are the signed-in account's.
 */
export default function AppLayout() {
  const { user } = useAuth();
  return (
    <AccountPrefsGate accountId={user?.profile.sub ?? null} accessToken={user?.access_token}>
      <AppShell />
    </AccountPrefsGate>
  );
}

function AppShell() {
  const { t } = useTranslation();
  const { language, choose } = useLanguageChoice();
  const { user } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const isMobile = useIsMobile();
  const [navCollapsed, setNavCollapsed] = useState(true);
  const { token } = theme.useToken();

  // Narrowing to phone width closes the rail rather than letting a 200px sider eat a
  // 390px screen. antd's own `breakpoint` prop is deliberately not used here: it drives
  // `collapsed` in both directions, so it would also force the rail *open* on every
  // desktop load, where the collapsed icon rail is the intended default.
  useEffect(() => {
    if (isMobile) {
      setNavCollapsed(true);
    }
  }, [isMobile]);

  // Named from this account's own record rather than from the token. The user-name claim carries
  // the protected label — a generated pseudonym for anyone who never set a display name — which
  // is the right thing to hand a third party and the wrong thing to show somebody about
  // themselves: on a shared machine it leaves no way to tell which account is signed in.
  const { data: me } = useMe();
  const accountName = me?.displayName ?? me?.email ?? user?.profile.email;
  // Nav visibility follows the caller's domain-level capabilities. There is no
  // route-level guard on purpose: the server refuses, the nav simply doesn't offer.
  const { data: capabilities } = useCapabilities();
  const can = (domain: AccessDomainName) => hasAccessAction(capabilities?.domains[domain], 'read');
  // The relation vocabulary is not a resource domain — it is installation-wide wording
  // every domain's links read from — so the rank, not a domain right, decides who is
  // offered the page that authors it.
  const isFullAdmin = useIsFullAdmin();
  // Asked once, and not watched. The rail wants one thing from this answer — whether there is a
  // neighbouring library this account may look through — and that cannot change without the server
  // being restarted. Whether a library is up right now changes on its own and is worth watching,
  // but only on a surface showing it: this component is mounted on every page for the whole of a
  // session, so a timer here would be a request twice a minute for every signed-in account, for
  // ever, to decide whether to draw one rail entry.
  const { data: photoLibraries } = usePhotoLibraries({ watchingHealth: false });
  // Asked only of a full administrator, the one reader the git server's page has.
  const gitServer = useGitServerShown(isFullAdmin);

  const section = sectionFor(location.pathname);
  // "/" is the map too: it is where every sign-in lands, and it shows the map unless the account
  // chose the dashboard (which redirects away from "/", so the pathname no longer matches). The
  // skip link still falls back to the page's content when no map canvas is on the page.
  const onMap = location.pathname === '/map' || location.pathname === '/';
  // A document's own page is not a sidebar destination of its own — documents are reached
  // through the cabinets they are filed in, so that is what stays lit while one is open.
  const selectedKey = section === 'documents' ? 'cabinets' : section;

  const navItems = buildNavItems(t, {
    can,
    // Gated on write, not read: every account can read the taxonomies, so a read check would
    // offer these pages to everyone. Authoring one decides what every row under it may say.
    taxonomyWrite: hasAccessAction(capabilities?.domains.taxonomies, 'write'),
    // Everyone with something to import has detection rules of their own to keep, so that page
    // is not an administrator's — only promoting a set to what a group or the installation
    // inherits is, and that is refused on the server.
    featureCreate: hasAccessAction(capabilities?.domains.features, 'create'),
    // Reading a spreadsheet into trips ends in creating them, and the server refuses the whole
    // screen — the preview included — to anyone who may not. A read check here would offer an
    // afternoon's review to somebody whose first request is turned down.
    //
    // Deliberately the domain-level right and not the wider answer the trip pages gate their
    // create control on. Somebody who may record trips only for their caving group can file one
    // through the form, but both import reviews open by asking for the right with no group
    // named — before a sheet or an archive is so much as read — so their first request here
    // would be refused, which is exactly the offer this gate exists not to make.
    tripLogCreate: hasAccessAction(capabilities?.domains.tripLogs, 'create'),
    // Three facts, all from the server: whether this account may reach the neighbouring photo
    // libraries at all, whether this installation has been given one, and whether it is currently
    // using any of them. None is a right of this application's own, and a page that could only say
    // "nothing to look through" is not worth a place on the rail — an installation that runs none
    // of these products, and one that has stopped using the ones it has, both have nothing behind
    // the page.
    photoLibrary:
      (photoLibraries?.mayRead ?? false)
      && (photoLibraries?.providers.some((library) => !library.suspended) ?? false),
    isFullAdmin,
    testDataGenerator: capabilities?.testDataGenerator ?? false,
    gitServer,
  });


  // The group holding the page being shown, so arriving from a link — a dashboard tile, a
  // notification — opens the rail on the page it landed on rather than on nothing.
  const openGroup = navItems.find(
    (item) => isNavGroup(item) && item.children.some((child) => child.key === selectedKey),
  )?.key;

  // Which groups are expanded. Controlled rather than left to antd's own state, because the
  // group of the page being shown has to open on arrival however the reader got there; antd's
  // `defaultOpenKeys` is read once at mount and would not reopen for a later navigation.
  //
  // Only ever added to by the arrival below. A group the reader collapsed by hand stays
  // collapsed until they open a page inside it, and opening one group does not close the
  // others — accordion behaviour here would keep shutting the group somebody had just opened
  // to compare two of its pages.
  //
  // Starts empty even when the landing page sits in a group, because the rail starts collapsed;
  // see the two effects below for why an open group and a collapsed rail must not coincide.
  const [openKeys, setOpenKeys] = useState<string[]>([]);

  // Arriving on a page opens the group holding it — but only once there is room to draw it
  // inline. Collapsed, antd renders an open group as a floating flyout beside the rail, and one
  // the reader never asked for sits over the page and swallows clicks on whatever is beneath
  // it. So the arrival waits for the rail rather than being suppressed at the point of use:
  // expand it and the group of the page being shown is open, which is what it is for.
  useEffect(() => {
    if (openGroup && !navCollapsed) {
      setOpenKeys((keys) => (keys.includes(openGroup) ? keys : [...keys, openGroup]));
    }
  }, [openGroup, navCollapsed]);

  // Narrowing the rail closes what was open, for that same reason from the other direction: a
  // group left open inline becomes a flyout over the page the moment the rail collapses under
  // it. Only on the transition — a group the reader opens *while* collapsed is their own
  // deliberate act and is theirs to keep, which is the whole difference between this and
  // refusing to hand antd any open key at all while the rail is narrow.
  useEffect(() => {
    if (navCollapsed) {
      setOpenKeys([]);
    }
  }, [navCollapsed]);

  return (
    <Layout style={{ height: '100%' }}>
      {/* First in the tab order, and out of sight until it has focus: without it a keyboard has to
          walk the header and every entry of the rail before it reaches the page. Moves focus
          rather than following its address, because on the map the hash is the camera's.
          On the map page it goes to the map itself: the page opens with the layer panel, whose
          every control would otherwise stand between the page's start and the map. The panel
          stays one Shift+Tab behind the map, in the order it is drawn. */}
      <a
        href={onMap ? `#${MAP_CANVAS_ID}` : '#main-content'}
        className="skip-link"
        onClick={(event) => {
          event.preventDefault();
          const target = (onMap && document.getElementById(MAP_CANVAS_ID)) || document.getElementById('main-content');
          target?.focus();
        }}
      >
        {onMap ? t('a11y.skipToMap') : t('a11y.skipToMain')}
      </a>
      <Layout.Header style={{ display: 'flex', alignItems: 'center' }}>
        {/* minWidth 0 lets this side give way when the controls on the right need the room, rather
            than the header growing wider than a phone's screen and taking the page with it. */}
        <Flex align="center" gap={10} style={{ flex: 1, minWidth: 0 }}>
          {/* On a phone the rail is off-canvas and this is the way back to it. antd's own answer,
              a tab hung off the rail's edge, floats over the page just under the header and hid
              the first letters of titles, buttons and help text on every phone page. */}
          {isMobile && (
            <Button
              type="text"
              data-testid="nav-toggle"
              icon={navCollapsed ? <MenuOutlined /> : <MenuFoldOutlined />}
              aria-label={navCollapsed ? t('a11y.openNav') : t('a11y.closeNav')}
              aria-expanded={!navCollapsed}
              aria-controls="app-nav"
              onClick={() => setNavCollapsed((collapsed) => !collapsed)}
              style={{ color: token.colorTextLightSolid, flex: 'none' }}
            />
          )}
          {/* On a light chip because the mark is mostly black line work: the passage drawn in it
              is all but invisible against the dark header, and inverting the image would take the
              red and blue of the survey marker with it. Width is left to follow the height so the
              chip cannot squash the drawing if the mark is ever replaced by one a different shape
              — only its own aspect ratio decides how wide it sits. */}
          <img
            src="/silexgis_1_op.png"
            alt=""
            height={26}
            style={{
              display: 'block',
              width: 'auto',
              background: token.colorBgContainer,
              borderRadius: token.borderRadius,
              padding: '2px 5px',
            }}
          />
          {/* Never wrapped: squeezed by the controls on the right, a wrapping name broke into one
              letter per line and spilled out of the bar. Below about 400px the stylesheet hides it
              and the mark alone stands for the application. */}
          <Typography.Title
            level={5}
            className="app-wordmark"
            data-testid="app-wordmark"
            style={{
              color: token.colorTextLightSolid,
              margin: 0,
              whiteSpace: 'nowrap',
              minWidth: 0,
              overflow: 'hidden',
              textOverflow: 'ellipsis',
            }}
          >
            {t('app.name')}
          </Typography.Title>
        </Flex>
        <Flex gap={16} align="center">
          {/* Sends the tracking reports this browser kept when a send got no answer, and counts
              them while there are any. Here because this is mounted for the whole of a session: a
              report has to leave when the connection returns, whichever page is on screen. Told
              whose session it is from the sign-in already in memory, which asks the server
              nothing — the account's own id, never its name. */}
          <HeldReportsSentinel accountId={user?.profile.sub ?? null} />
          <NotificationBell />
          <Select
            size="small"
            value={language}
            onChange={choose}
            options={[
              { value: 'en', label: 'EN' },
              { value: 'ro', label: 'RO' },
            ]}
            aria-label={t('common.language')}
          />
          {/* Opened by a press, on a real button. A menu that opens when the pointer merely passes
              over it drops across the page's own top-right action whenever the pointer comes to
              rest on the name — after closing a drawer by its corner, say — and the button under
              it cannot be pressed until the pointer is taken somewhere else and brought back. And
              a name that is not a button cannot be reached from the keyboard at all, which left
              signing out to the mouse. */}
          <Dropdown
            trigger={['click']}
            menu={{
              items: [
                // On a phone the button shows only the avatar, so the menu is where the account
                // is named — which account is signed in is worth seeing on a shared device.
                ...(isMobile
                  ? [{ key: 'account', icon: <UserOutlined />, label: accountName, disabled: true }]
                  : []),
                {
                  key: 'settings',
                  icon: <SettingOutlined />,
                  label: t('nav.settings'),
                  // Straight to the first section, so the index redirect never shows.
                  onClick: () => navigate('/settings/profile'),
                },
                {
                  // With the account rather than on the rail: a saved filter is somebody's own
                  // object, made from a list screen and kept wherever they work.
                  key: 'saved-filters',
                  icon: <FilterOutlined />,
                  label: t('savedFilters.title'),
                  onClick: () => navigate('/saved-filters'),
                },
                {
                  key: 'signout',
                  icon: <LogoutOutlined />,
                  label: t('auth.signOut'),
                  onClick: () => {
                    void signOutOfThisBrowser('/');
                  },
                },
              ],
            }}
          >
            <Button
              type="text"
              data-testid="account-menu"
              // No padding and no border of its own: on a phone the header has no width to spare,
              // and the two pixels of a button's transparent border are enough to wrap the
              // application's name onto a second line.
              style={{ color: token.colorTextLightSolid, paddingInline: 0, border: 'none' }}
              // On a phone the name is not drawn — a long one ran past the screen's right edge and
              // made every signed-in page wider than the phone — but the button still carries it.
              aria-label={isMobile ? accountName : undefined}
            >
              <Avatar
                size="small"
                src={me?.avatarUrl ?? undefined}
                icon={<UserOutlined />}
                style={isMobile ? undefined : { marginInlineEnd: 8 }}
              />
              {!isMobile && accountName}
            </Button>
          </Dropdown>
        </Flex>
      </Layout.Header>
      <Layout>
        <Layout.Sider
          collapsible
          collapsed={navCollapsed}
          onCollapse={setNavCollapsed}
          // Below md there is no room for the icon rail: zero width takes it off-canvas, and the
          // header's menu button brings it back instead of antd's edge tab.
          collapsedWidth={isMobile ? 0 : undefined}
          trigger={isMobile ? null : undefined}
          theme="light"
          data-testid="app-sider"
        >
          <nav id="app-nav" aria-label={t('a11y.mainNav')}>
            <Menu
              mode="inline"
              selectedKeys={[selectedKey]}
              // Handed over as it stands, collapsed or not. Which groups may be open while the
              // rail is narrow is decided where the state is kept, not here: filtering it out at
              // this point cannot tell a group that opened itself on arrival from one the reader
              // clicked the icon for, so it suppressed both and the collapsed rail — which is how
              // the rail opens — stopped opening any group at all.
              openKeys={openKeys}
              onOpenChange={setOpenKeys}
              // "/map" rather than "/": the root dispatches to the dashboard for users who
              // chose it as their landing page, which would make this item unable to reach the map.
              onClick={({ key }) => {
                navigate(key === 'map' ? '/map' : `/${key}`);
                // Off-canvas, the rail covers the content it just navigated to.
                if (isMobile) {
                  setNavCollapsed(true);
                }
              }}
              items={navItems}
            />
          </nav>
        </Layout.Sider>
        <Layout.Content id="main-content" tabIndex={-1} className="app-main" style={{ overflow: 'auto' }}>
          {/* A screen that fails takes only itself down, not the navigation around it; keyed
              by the address so that going somewhere else is also the way out of the failure. */}
          <ErrorBoundary key={location.pathname}>
            <Outlet />
          </ErrorBoundary>
          <WelcomeDialog />
        </Layout.Content>
      </Layout>
    </Layout>
  );
}
