// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Card, Flex, Select, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import { useTranslation } from 'react-i18next';
import { useSaveAccountPreferences } from '../../api/hooks/accountPrefs.ts';
import { meProblemMessage } from './meProblems.ts';
import SettingSwitchRow from './SettingSwitchRow.tsx';
import {
  DEFAULT_APPEARANCE,
  useUiPrefsStore,
  type Appearance,
  type DensityPref,
  type LandingPage,
  type ThemePref,
} from '../../stores/uiPrefsStore.ts';

/**
 * Appearance and accessibility.
 *
 * Two cards, because the split is real and worth showing: what follows the person to every
 * machine they sign in on, and what belongs to this browser. Reduced motion is a need, not a
 * per-device taste, so it travels; map controls hidden to make room on a phone would be wrong
 * on a workstation, so that does not.
 *
 * The language is not here: it is not a matter of looks, and lives under Account.
 *
 * Each control writes the local copy immediately and saves in the background — a theme switch
 * that waited for a round trip before repainting would feel broken.
 */
export default function AccessibilitySettingsPage() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const appearance = useUiPrefsStore((s) => s.appearance);
  const setAppearance = useUiPrefsStore((s) => s.setAppearance);
  const landingPage = useUiPrefsStore((s) => s.landingPage);
  const setLandingPage = useUiPrefsStore((s) => s.setLandingPage);
  const mapChromeHidden = useUiPrefsStore((s) => s.mapChromeHidden);
  const setMapChromeHidden = useUiPrefsStore((s) => s.setMapChromeHidden);
  const overviewMap = useUiPrefsStore((s) => s.overviewMap);
  const setOverviewMap = useUiPrefsStore((s) => s.setOverviewMap);

  // What the account has stored was taken at sign-in; a change here is written through the one
  // writer of the account's preferences — at once, so a failure can be said here — which merges it
  // into the stored document rather than replacing the document with this page's part of it.
  const save = useSaveAccountPreferences();
  const saveNow = () => save.mutate(undefined, { onError: (error) => message.error(meProblemMessage(error, t)) });

  const update = (patch: Partial<Appearance>) => {
    setAppearance(patch);
    saveNow();
  };

  return (
    <Flex vertical gap={16}>
      <Card size="small" title={t('settings.accessibility.heading')}>
        <Flex vertical gap={16}>
          <Typography.Text type="secondary">{t('settings.accessibility.intro')}</Typography.Text>

          <Flex gap={12} align="center" wrap>
            <Typography.Text style={{ minWidth: 160 }}>{t('settings.accessibility.theme')}</Typography.Text>
            <Select
              style={{ width: 200 }}
              value={appearance.theme}
              onChange={(theme: ThemePref) => update({ theme })}
              aria-label={t('settings.accessibility.theme')}
              options={(['system', 'light', 'dark'] as const).map((value) => ({
                value,
                label: t(`settings.accessibility.themeValues.${value}`),
              }))}
            />
          </Flex>

          <Flex gap={12} align="center" wrap>
            <Typography.Text style={{ minWidth: 160 }}>{t('settings.accessibility.density')}</Typography.Text>
            <Select
              style={{ width: 200 }}
              value={appearance.density}
              onChange={(density: DensityPref) => update({ density })}
              aria-label={t('settings.accessibility.density')}
              options={(['comfortable', 'compact'] as const).map((value) => ({
                value,
                label: t(`settings.accessibility.densityValues.${value}`),
              }))}
            />
          </Flex>

          <SettingSwitchRow
            label={t('settings.accessibility.reduceMotion')}
            checked={appearance.reduceMotion}
            onChange={(reduceMotion) => update({ reduceMotion })}
            description={t('settings.accessibility.reduceMotionHint')}
          />

          <SettingSwitchRow
            label={t('settings.accessibility.highContrast')}
            checked={appearance.highContrast === true}
            onChange={(highContrast) => update({ highContrast })}
            description={t('settings.accessibility.highContrastHint')}
            testId="settings-high-contrast"
          />

          <SettingSwitchRow
            label={t('settings.accessibility.overviewMap')}
            checked={overviewMap}
            onChange={(open) => {
              setOverviewMap(open);
              saveNow();
            }}
            description={t('settings.accessibility.overviewMapHint')}
          />
        </Flex>
      </Card>

      <Card size="small" title={t('settings.accessibility.deviceOnly')}>
        <Flex vertical gap={16}>
          <Typography.Text type="secondary">{t('settings.accessibility.deviceOnlyIntro')}</Typography.Text>

          <Flex gap={12} align="center" wrap>
            <Typography.Text style={{ minWidth: 160 }}>{t('settings.accessibility.landingPage')}</Typography.Text>
            <Select
              style={{ width: 200 }}
              value={landingPage}
              onChange={(page: LandingPage) => setLandingPage(page)}
              aria-label={t('settings.accessibility.landingPage')}
              options={(['map', 'dashboard'] as const).map((value) => ({
                value,
                label: t(`settings.accessibility.landingValues.${value}`),
              }))}
            />
          </Flex>

          <SettingSwitchRow
            label={t('settings.accessibility.mapChrome')}
            checked={mapChromeHidden}
            onChange={setMapChromeHidden}
            description={t('settings.accessibility.mapChromeHint')}
          />

          <Flex>
            {/* Puts back what this page shows and nothing else. The rendering budgets kept for
                this browser are set on the advanced page and have their own way back there; a
                button here that emptied them would do it where nobody is looking. */}
            <Button
              onClick={() => {
                setMapChromeHidden(false);
                setLandingPage('map');
                update(DEFAULT_APPEARANCE);
                message.success(t('settings.accessibility.resetDone'));
              }}
            >
              {t('settings.accessibility.reset')}
            </Button>
          </Flex>
        </Flex>
      </Card>
    </Flex>
  );
}
