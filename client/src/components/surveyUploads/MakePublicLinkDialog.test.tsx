// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ComponentProps } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';

/**
 * What the dialog sends is what the person last saw chosen, however quickly they chose it.
 *
 * In a browser the dialog reports that it has opened only when its opening motion ends, and it can
 * be used before that. Here nothing moves, so the report is held back and made by the test.
 */
const mint = vi.fn();
let reportOpened: ((open: boolean) => void) | undefined;

vi.mock('antd', async () => {
  const actual = await vi.importActual<typeof import('antd')>('antd');
  function Modal({ afterOpenChange, ...rest }: ComponentProps<typeof actual.Modal>) {
    reportOpened = afterOpenChange;
    return <actual.Modal {...rest} />;
  }
  return { ...actual, Modal };
});
vi.mock('../../api/hooks.ts', async () => ({
  ...(await vi.importActual<typeof import('../../api/hooks.ts')>('../../api/hooks.ts')),
  useMintSurveyUploadPublicLink: () => ({ mutateAsync: mint, isPending: false }),
}));

const { default: MakePublicLinkDialog } = await import('./MakePublicLinkDialog.tsx');

const onClose = vi.fn();
function dialog(over: Partial<ComponentProps<typeof MakePublicLinkDialog>> = {}) {
  return (
    <App>
      <MakePublicLinkDialog
        uploadId="u1" open onClose={onClose} initialAudience="public" caveProtected={false} replacing={false} {...over}
      />
    </App>
  );
}
const signedIn = () => screen.getByRole('radio', { name: /Signed-in accounts only/ });
const anyone = () => screen.getByRole('radio', { name: /Anyone with the link/ });

describe('MakePublicLinkDialog', () => {
  beforeEach(() => {
    mint.mockReset().mockResolvedValue(undefined);
    onClose.mockReset();
    reportOpened = undefined;
  });

  it('keeps an audience chosen before the opening motion ended', async () => {
    render(dialog());
    fireEvent.click(signedIn());
    act(() => reportOpened?.(true));
    expect(signedIn()).toBeChecked();
    fireEvent.click(screen.getByTestId('survey-upload-link-dialog-ok'));
    await waitFor(() => expect(mint).toHaveBeenCalledWith({ id: 'u1', audience: 'organization', allowProtected: false }));
  });

  it('keeps an acknowledgement given before the opening motion ended', () => {
    render(dialog({ caveProtected: true }));
    fireEvent.click(screen.getByTestId('survey-upload-link-acknowledge'));
    act(() => reportOpened?.(true));
    expect(screen.getByTestId('survey-upload-link-acknowledge')).toBeChecked();
  });

  it('follows a default that arrives late, until something is chosen', () => {
    const { rerender } = render(dialog());
    expect(anyone()).toBeChecked();
    rerender(dialog({ initialAudience: 'organization' }));
    expect(signedIn()).toBeChecked();
    fireEvent.click(anyone());
    rerender(dialog({ initialAudience: 'organization' }));
    expect(anyone()).toBeChecked();
  });

  it('starts afresh each time it is opened, however it was closed', async () => {
    const { rerender } = render(dialog({ caveProtected: true, initialAudience: 'organization' }));
    for (const close of ['Cancel', 'Make the link']) {
      fireEvent.click(anyone());
      fireEvent.click(screen.getByTestId('survey-upload-link-acknowledge'));
      onClose.mockReset();
      fireEvent.click(close === 'Cancel' ? screen.getByRole('button', { name: 'Cancel' }) : screen.getByTestId('survey-upload-link-dialog-ok'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      rerender(dialog({ caveProtected: true, initialAudience: 'organization', open: false }));
      rerender(dialog({ caveProtected: true, initialAudience: 'organization' }));
      expect(signedIn()).toBeChecked();
      expect(screen.getByTestId('survey-upload-link-acknowledge')).not.toBeChecked();
    }
  });
});
