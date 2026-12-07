// SPDX-License-Identifier: AGPL-3.0-or-later
import { act, cleanup, fireEvent, render, renderHook, screen } from '@testing-library/react';
import { App } from 'antd';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import type { SurveyModelInfo } from '../../api/hooks.ts';
import type { SurveyViewerFeature } from '../../caveview/surveyViewerHost.ts';
import { useSurveyViewerChoice, type SurveyViewerChoice } from '../../caveview/useSurveyViewerChoice.ts';
import { useUiPrefsStore } from '../../stores/uiPrefsStore.ts';

// Both panels are faked: what is tested here is which one is mounted and what is said around it.
const second = vi.hoisted(() => ({ lost: [] as SurveyViewerFeature[], unusable: false }));
vi.mock('./CaveViewPanel.tsx', () => ({
  default: ({ stationMedia, compare }: { stationMedia?: unknown; compare?: unknown }) => (
    <div data-testid="fake-caveview" data-media={String(stationMedia !== undefined)} data-compare={String(compare !== undefined)} />
  ),
}));
vi.mock('./SecondViewerPanel.tsx', async () => {
  const { useEffect } = await import('react');
  return {
    default: function FakeSecondViewerPanel({
      onLostChange,
      onUnusable,
      stationCard,
      fullView,
    }: {
      onLostChange?: (lost: readonly SurveyViewerFeature[]) => void;
      onUnusable: () => void;
      stationCard?: boolean;
      fullView?: { onOffer?: (offer: { open(): void } | null) => void };
    }) {
      useEffect(() => {
        if (second.unusable) onUnusable();
        else onLostChange?.(second.lost);
      }, [onLostChange, onUnusable]);
      const onOffer = fullView?.onOffer;
      useEffect(() => {
        onOffer?.({ open: () => {} });
        return () => onOffer?.(null);
      }, [onOffer]);
      return <div data-testid="fake-second-viewer" data-card={String(stationCard)} />;
    },
  };
});

import SurveyViewer, { type SurveyViewerProps } from './SurveyViewer.tsx';
import SurveyViewerSwitch from './SurveyViewerSwitch.tsx';

const MODEL = { id: 'm', name: 'P8_Master', format: 'survex3d', modelUrl: 'http://files.local/m' } as unknown as SurveyModelInfo;
const COMPARE = { current: { id: 'm' }, others: [{ id: 'other' }] } as unknown as SurveyViewerProps['compare'];

beforeEach(() => {
  useUiPrefsStore.setState({ surveyViewer: undefined });
  second.lost = [];
  second.unusable = false;
});

afterEach(async () => {
  cleanup();
  await i18n.changeLanguage('en');
});

/** A place: the switch and the viewer, sharing one choice. */
function Place(props: Partial<SurveyViewerProps>) {
  const choice = useSurveyViewerChoice('modelWindow');
  return (
    <App>
      <SurveyViewerSwitch choice={choice} labelled />
      <SurveyViewer choice={choice} place="modelWindow" model={MODEL} height="300px" {...props} />
    </App>
  );
}

describe('SurveyViewer', () => {
  it('mounts exactly one viewer, the one chosen, and gives the embedded one what only it draws', () => {
    render(<Place stationMedia={new Map([['p8.1', []]])} compare={COMPARE} />);
    expect(screen.getByTestId('fake-caveview')).toHaveAttribute('data-media', 'true');
    expect(screen.getByTestId('fake-caveview')).toHaveAttribute('data-compare', 'true');
    expect(screen.queryByTestId('fake-second-viewer')).not.toBeInTheDocument();
    expect(screen.queryByTestId('survey-viewer-without')).not.toBeInTheDocument();

    fireEvent.click(screen.getByText('LochViewer'));
    expect(screen.queryByTestId('fake-caveview')).not.toBeInTheDocument();
    expect(screen.getByTestId('fake-second-viewer')).toHaveAttribute('data-card', 'true');
  });

  it('says under the second viewer what the place does without there, and only what it really has to miss', () => {
    useUiPrefsStore.setState({ surveyViewer: 'lochviewer' });
    second.lost = ['stationPick', 'focus', 'stationList'];
    render(<Place stationMedia={new Map([['p8.1', []]])} compare={COMPARE} />);
    const line = screen.getByTestId('survey-viewer-without');
    expect(line).toHaveTextContent(i18n.t('caveview.viewer.viewingOnly'));
    expect(line).toHaveTextContent(i18n.t('caveview.viewer.without.stationMedia'));
    expect(line).toHaveTextContent(i18n.t('caveview.viewer.without.compare'));
    cleanup();

    // No pictures linked, no other survey, a file whose names are stored: nothing to say.
    second.lost = [];
    render(<Place stationMedia={new Map()} compare={{ ...COMPARE!, others: [] }} />);
    expect(screen.queryByTestId('survey-viewer-without')).not.toBeInTheDocument();
  });

  it('hands the place a way to open the whole interface in a window only while the second viewer is shown', () => {
    const onOffer = vi.fn();
    const fullView = { source: { kind: 'model' as const, id: 'm' }, onOffer };
    render(<Place fullView={fullView} />);
    // CaveView has no whole interface of another program to open.
    expect(onOffer).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText('LochViewer'));
    expect(onOffer).toHaveBeenLastCalledWith(expect.objectContaining({ open: expect.any(Function) }));
    fireEvent.click(screen.getByText('CaveView'));
    expect(onOffer).toHaveBeenLastCalledWith(null);
  });

  it('goes back to the embedded viewer when the second cannot serve the place, says so, and remembers nothing', () => {
    useUiPrefsStore.setState({ surveyViewer: 'lochviewer' });
    second.unusable = true;
    render(<Place />);
    expect(screen.getByTestId('fake-caveview')).toBeInTheDocument();
    expect(screen.getByTestId('survey-viewer-fell-back')).toHaveTextContent(i18n.t('caveview.viewer.fellBack'));
    expect(useUiPrefsStore.getState().surveyViewer).toBe('lochviewer');
  });
});

describe('SurveyViewerSwitch', () => {
  it('names the two viewers alike in every language, under a label that says what is chosen', async () => {
    await act(() => i18n.changeLanguage('ro'));
    render(<Place />);
    expect(screen.getByText('CaveView')).toBeInTheDocument();
    expect(screen.getByText('LochViewer')).toBeInTheDocument();
    expect(screen.getByText('Vizualizator 3D')).toBeInTheDocument();
    expect(screen.getByTestId('survey-viewer-switch')).toHaveAttribute('aria-label', 'Vizualizator 3D');
  });

  it('draws nothing where the place offers one viewer', () => {
    const { result } = renderHook(() => useSurveyViewerChoice('modelWindow'));
    const one: SurveyViewerChoice = { ...result.current, offered: ['caveview'] };
    render(
      <App>
        <SurveyViewerSwitch choice={one} labelled />
      </App>,
    );
    expect(screen.queryByTestId('survey-viewer-switch')).not.toBeInTheDocument();
    expect(screen.queryByText('Vizualizator 3D')).not.toBeInTheDocument();
  });
});
