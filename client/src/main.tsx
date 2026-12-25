// SPDX-License-Identifier: AGPL-3.0-or-later
import { StrictMode, useEffect, useMemo, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { SearchOutlined } from '@ant-design/icons';
import { App as AntApp, ConfigProvider } from 'antd';
import enUS from 'antd/locale/en_US';
import roRO from 'antd/locale/ro_RO';
import { useTranslation } from 'react-i18next';
import 'ol/ol.css';
import './i18n';
import './index.css';
import App from './App.tsx';
import { QueryProvider } from './api/QueryProvider.tsx';
import ErrorBoundary from './components/ErrorBoundary.tsx';
import ErrorReferences from './components/ErrorReference.tsx';
import { buildFormConfig } from './components/formConfig.ts';
import { useScrollableTablesReachable } from './components/a11y/scrollableTables.ts';
import { useTabOverflowButtonsWithdrawn } from './components/a11y/tabOverflow.ts';
import { installErrorReporting } from './diagnostics/reporter.ts';
import { useUiPrefsStore } from './stores/uiPrefsStore.ts';
import { buildThemeConfig, resolveDark } from './theme.ts';

// Before anything renders, so that a failure while the application is starting up is reported
// rather than being the one class of failure this never sees. While developing it reports to the
// development server; a built application reports to the installation's own API, for a signed-in
// account only.
installErrorReporting();

/**
 * antd locale follows the i18next language: component-internal strings, and a date picker's
 * chrome — its placeholders, its "Today" button. A picker's *calendar* comes from elsewhere:
 * the weekday initials, the month names and the day a week starts on are dayjs's, and the
 * locale registration that supplies them lives beside the i18next setup.
 */
function Root() {
  const { i18n, t } = useTranslation();
  const appearance = useUiPrefsStore((s) => s.appearance);
  const [, setSystemTick] = useState(0);
  // Rebuilt when the language changes, which hands out a new `t`.
  const formConfig = useMemo(() => buildFormConfig(t), [t]);
  // Every table's sideways scroller, once for the whole application: see the hook for why.
  useScrollableTablesReachable(t('a11y.scrollableTable'), (position, count) =>
    t('a11y.scrollableTableNumbered', { position, count }),
  );
  // Every tab bar's overflow button, likewise.
  useTabOverflowButtonsWithdrawn();

  // Following the system theme means reacting when the system changes it, not only at load.
  useEffect(() => {
    if (appearance.theme !== 'system' || typeof window.matchMedia !== 'function') {
      return;
    }

    const query = window.matchMedia('(prefers-color-scheme: dark)');
    const onChange = () => setSystemTick((tick) => tick + 1);
    query.addEventListener('change', onChange);
    return () => query.removeEventListener('change', onChange);
  }, [appearance.theme]);

  // Keeps the pre-mount script's decision in step with the live one, so the page background and
  // the reduced-motion rules follow a change made after load.
  useEffect(() => {
    const root = document.documentElement;
    root.dataset.theme = resolveDark(appearance.theme) ? 'dark' : 'light';
    root.dataset.reduceMotion = String(appearance.reduceMotion);
    root.dataset.contrast = appearance.highContrast ? 'high' : 'standard';
  }, [appearance]);

  return (
    <ConfigProvider
      theme={buildThemeConfig(appearance)}
      locale={i18n.resolvedLanguage === 'ro' ? roRO : enUS}
      // A search field's button holds nothing but its icon, so it was named by the icon's English
      // glyph name, "search", in either language. Named here once for every search field.
      inputSearch={{ searchIcon: <SearchOutlined aria-label={t('a11y.search')} /> }}
      form={formConfig}
    >
      {/* antd App provides the context consumed by App.useApp() (message/modal/notification). */}
      <AntApp style={{ height: '100%' }}>
        {/* Inside the providers, so the screen it falls back to is themed and translated like the
            rest of the application. What it cannot catch is a failure in the component above it,
            which is only this file's theme and locale plumbing. */}
        <ErrorBoundary>
          <ErrorReferences>
            <QueryProvider>
              <App />
            </QueryProvider>
          </ErrorReferences>
        </ErrorBoundary>
      </AntApp>
    </ConfigProvider>
  );
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Root />
  </StrictMode>,
);
