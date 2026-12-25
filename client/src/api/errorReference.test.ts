// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, expect, it, vi } from 'vitest';
import { noteFailedResponse, noteFailure, referenceOf, takeReference } from './errorReference.ts';

const TRACE = '00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01';

afterEach(() => {
  vi.useRealTimers();
  takeReference();
});

it('reads the reference out of a trace id, travelling or alone', () => {
  expect(referenceOf(TRACE)).toBe('0af76519');
  expect(referenceOf('0af7651916cd43dd8448eb211c80319c')).toBe('0af76519');
  expect(referenceOf('0HN7:0001')).toBeNull();
  expect(referenceOf(null)).toBeNull();
});

it('gives a failure’s reference to one message only', () => {
  noteFailure(500, { traceId: TRACE });
  expect(takeReference()).toBe('0af76519');
  expect(takeReference()).toBeNull();
});

it('gives no reference to a message shown well after the failure', () => {
  vi.useFakeTimers();
  noteFailure(500, { traceId: TRACE });
  vi.advanceTimersByTime(1500);
  expect(takeReference()).toBeNull();
});

it('leaves out a sign-in that ran out, and forgets an earlier failure when the next has no reference', () => {
  noteFailure(401, { traceId: TRACE });
  expect(takeReference()).toBeNull();
  noteFailure(500, { traceId: TRACE });
  noteFailure(502, undefined);
  expect(takeReference()).toBeNull();
});

it('reads a failed answer without taking its body from the caller', async () => {
  const response = new Response(JSON.stringify({ traceId: TRACE }), {
    status: 409,
    headers: { 'Content-Type': 'application/problem+json' },
  });
  await noteFailedResponse(response);
  expect(takeReference()).toBe('0af76519');
  await expect(response.json()).resolves.toEqual({ traceId: TRACE });
});

it('is no obstacle to an answer that is not what it says', async () => {
  await noteFailedResponse(new Response('<html>', { status: 502, headers: { 'Content-Type': 'application/json' } }));
  await noteFailedResponse({ ok: false, status: 500 } as Response);
  expect(takeReference()).toBeNull();
});
