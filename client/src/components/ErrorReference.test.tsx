// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it } from 'vitest';
import '../i18n';
import { ApiError } from '../api/client.ts';
import { noteFailure } from '../api/errorReference.ts';
import ErrorReferences from './ErrorReference.tsx';
import ReadFailedAlert from './ReadFailedAlert.tsx';

const TRACE = '00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01';

function Screen() {
  const { message } = App.useApp();
  return (
    <>
      <button onClick={() => message.error('Could not save.')}>plain</button>
      <button onClick={() => message.error({ content: 'Could not send.', key: 'send' })}>keyed</button>
    </>
  );
}

const show = () =>
  render(
    <App>
      <ErrorReferences>
        <Screen />
      </ErrorReferences>
    </App>,
  );

it('ends an error message with the reference of the request that failed, its words still whole', async () => {
  show();
  noteFailure(500, { traceId: TRACE });
  fireEvent.click(screen.getByText('plain'));
  expect(await screen.findByText('Could not save.')).toBeInTheDocument();
  expect(screen.getByTestId('error-reference')).toHaveTextContent('0af76519');
});

it('does the same for a message given as an object', async () => {
  show();
  noteFailure(500, { traceId: TRACE });
  fireEvent.click(screen.getByText('keyed'));
  expect(await screen.findByText('Could not send.')).toBeInTheDocument();
  expect(screen.getByTestId('error-reference')).toHaveTextContent('0af76519');
});

it('adds nothing to a message no failed request led to', async () => {
  show();
  fireEvent.click(screen.getByText('plain'));
  expect(await screen.findByText('Could not save.')).toBeInTheDocument();
  expect(screen.queryByTestId('error-reference')).toBeNull();
});

it('names the reference a failed read carries', () => {
  render(
    <ReadFailedAlert
      isError
      error={new ApiError(500, undefined, undefined, { traceId: TRACE })}
      held={false}
      onRetry={() => undefined}
    />,
  );
  expect(screen.getByTestId('error-reference')).toHaveTextContent('0af76519');
});
