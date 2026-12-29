// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../api/client.ts';
import type { WithheldLayer } from '../../api/hooks.ts';

const removed = vi.fn();
let layers: WithheldLayer[] | undefined;

vi.mock('../../api/hooks.ts', () => ({
  useWithheldLayers: () => ({ data: layers }),
  useDeleteWithheldLayer: () => ({ mutateAsync: removed }),
}));

const { default: WithheldLayers } = await import('./WithheldLayers.tsx');

const show = () =>
  render(
    <App>
      <WithheldLayers />
    </App>,
  );

afterEach(cleanup);

describe('WithheldLayers', () => {
  beforeEach(() => {
    removed.mockReset();
    layers = undefined;
  });

  it('says nothing while there is nothing to say', () => {
    show();
    expect(screen.queryByTestId('withheld-layers')).toBeNull();
    cleanup();
    layers = [];
    show();
    expect(screen.queryByTestId('withheld-layers')).toBeNull();
  });

  it('names each by its kind and day, and offers to delete only what may be deleted', () => {
    layers = [
      { id: 'a', kind: 'vectorLayer', uploadedOn: '2026-03-04', canDelete: true },
      { id: 'b', kind: 'map', uploadedOn: '2026-05-06', canDelete: false },
    ];
    show();
    const lines = within(screen.getByTestId('withheld-layers')).getAllByRole('listitem');
    expect(lines).toHaveLength(2);
    expect(lines[0]).toHaveTextContent(/vector layer/i);
    expect(lines[0]).toHaveTextContent('2026');
    expect(lines[1]).toHaveTextContent(/map/i);
    expect(within(lines[0]).getByRole('button')).toBeInTheDocument();
    expect(within(lines[1]).queryByRole('button')).toBeNull();
  });

  it('deletes the one asked for once it is confirmed, and says why when it is refused', async () => {
    layers = [{ id: 'a', kind: 'map', uploadedOn: '2026-03-04', canDelete: true }];
    removed.mockRejectedValue(new ApiError(403));
    show();
    fireEvent.click(within(screen.getByTestId('withheld-layers')).getByRole('button'));
    expect(removed).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(removed).toHaveBeenCalledWith('a'));
    expect(await screen.findByText(/may not do this/i)).toBeInTheDocument();
  });
});
