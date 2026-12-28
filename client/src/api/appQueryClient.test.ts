// SPDX-License-Identifier: AGPL-3.0-or-later
import { QueryObserver } from '@tanstack/react-query';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AppQueryClient } from './appQueryClient.ts';

/** A query on screen whose reads are answered by hand, in the order they were made. */
function onScreen(client: AppQueryClient, key: string) {
  const reads: { answer: (value: string) => void; fail: (reason: Error) => void }[] = [];
  const observer = new QueryObserver(client, {
    queryKey: [key],
    queryFn: () => new Promise<string>((answer, fail) => reads.push({ answer, fail })),
    retry: false,
  });
  stops.push(observer.subscribe(() => {}));
  return { reads, shown: () => client.getQueryData<string>([key]) };
}

let held: AppQueryClient;
function freshClient() {
  held = new AppQueryClient();
  return held;
}

const stops: (() => void)[] = [];
afterEach(() => {
  stops.splice(0).forEach((stop) => stop());
});

const settle = () => new Promise((resolve) => setTimeout(resolve, 20));

describe('marking a query stale while its first read is under way', () => {
  it('reads it once more after the first answer, and ends once that is there', async () => {
    const list = onScreen(freshClient(), 'list');
    expect(list.reads).toHaveLength(1);

    const done = vi.fn();
    void held.invalidateQueries({ queryKey: ['list'] }).then(done);
    await settle();
    // The running read is not called off, and nothing is asked beside it.
    expect(list.reads).toHaveLength(1);

    list.reads[0]!.answer('before the write');
    await vi.waitFor(() => expect(list.reads).toHaveLength(2));
    expect(list.shown()).toBe('before the write');
    expect(done).not.toHaveBeenCalled();

    list.reads[1]!.answer('after the write');
    await vi.waitFor(() => expect(done).toHaveBeenCalled());
    expect(list.shown()).toBe('after the write');
    expect(list.reads).toHaveLength(2);
  });

  it('does not ask again for one whose first read failed', async () => {
    const list = onScreen(freshClient(), 'list');
    const marked = held.invalidateQueries({ queryKey: ['list'] });
    list.reads[0]!.fail(new Error('refused'));
    await marked;
    await settle();
    expect(list.reads).toHaveLength(1);
  });

  it('leaves the queries it was not asked about alone', async () => {
    const client = freshClient();
    const list = onScreen(client, 'list');
    const other = onScreen(client, 'other');
    const marked = client.invalidateQueries({ queryKey: ['list'] });
    other.reads[0]!.answer('other');
    list.reads[0]!.answer('before');
    await vi.waitFor(() => expect(list.reads).toHaveLength(2));
    list.reads[1]!.answer('after');
    await marked;
    expect(other.reads).toHaveLength(1);
  });

  it('asks nothing again when only the mark was asked for', async () => {
    const list = onScreen(freshClient(), 'list');
    await held.invalidateQueries({ queryKey: ['list'], refetchType: 'none' });
    list.reads[0]!.answer('before');
    await settle();
    expect(list.reads).toHaveLength(1);
  });
});

it('reads a query that has its answer once, as the library does', async () => {
  const list = onScreen(freshClient(), 'list');
  list.reads[0]!.answer('first');
  await vi.waitFor(() => expect(list.shown()).toBe('first'));
  const marked = held.invalidateQueries({ queryKey: ['list'] });
  list.reads[1]!.answer('second');
  await marked;
  await settle();
  expect(list.reads).toHaveLength(2);
});
