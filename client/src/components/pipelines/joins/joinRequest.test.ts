// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import type { JoinRequest } from '../../../api/hooks.ts';
import {
  EMPTY_JOIN_REQUEST,
  fitsSimple,
  sameRequest,
  simpleTieOf,
  tieFor,
  tiedStations,
  withSimpleTie,
  withStation,
  withoutPositions,
} from './joinRequest.ts';

const tie = { new: '0@branch', project: '12@north.system' };
const simple = withSimpleTie(null, tie);
const fix = { kind: 'fix', station: { side: 'new', name: '3@branch' }, cs: 'UTM34N', x: '500000', y: '5100000', z: '800' };

describe('the request of a join', () => {
  it('is one tie of two stations in the short form, and nothing else said', () => {
    expect(simple).toEqual({
      version: 1,
      nest: false,
      sketches: true,
      ties: [{ kind: 'equate', stations: [{ side: 'new', name: '0@branch' }, { side: 'project', name: '12@north.system' }] }],
    });
    expect(simpleTieOf(simple)).toEqual(tie);
  });

  it('keeps what the short form does not show, and a member this client does not know', () => {
    const held = { ...simple, comment: 'one line', ofTomorrow: { a: 1 } } as JoinRequest;
    const changed = withSimpleTie(held, { ...tie, project: '13@north.system' });
    expect(changed).toMatchObject({ comment: 'one line', ofTomorrow: { a: 1 } });
    expect(simpleTieOf(changed)?.project).toBe('13@north.system');
  });

  it('fits the short form only when the short form can show all of it', () => {
    expect(fitsSimple(null)).toBe(true);
    expect(fitsSimple(EMPTY_JOIN_REQUEST)).toBe(true);
    expect(fitsSimple(simple)).toBe(true);
    // What the server writes back for the members nobody touched.
    expect(fitsSimple({ ...simple, place: null, folder: null, maps: null, comment: null, declination: null })).toBe(true);
    const more: Partial<JoinRequest>[] = [
      { ties: [...simple.ties!, ...simple.ties!] },
      { ties: [fix] },
      { place: { file: 'a.th', survey: 'a' } },
      { nest: true },
      { folder: '' },
      { ownFixes: 'keep' },
      { sketches: false },
      { maps: [{ map: 'a', into: 'b' }] },
      { declination: '4.5' },
      { comment: 'x' },
      { version: 2 },
      { ofTomorrow: 1 } as unknown as Partial<JoinRequest>,
    ];
    for (const member of more) {
      expect(fitsSimple({ ...simple, ...member }), JSON.stringify(member)).toBe(false);
    }
  });

  it('does not fit the short form with three stations in one tie', () => {
    const three = { ...simple, ties: [{ kind: 'equate', stations: [...simple.ties![0]!.stations!, { side: 'project', name: '9@system' }] }] };
    expect(fitsSimple(three)).toBe(false);
  });

  it('compares what is asked for, not how it is written', () => {
    expect(sameRequest(simple, { ...simple, place: null, maps: [] })).toBe(true);
    expect(sameRequest({ version: 1, nest: false, sketches: true }, { sketches: true, nest: false, version: 1 })).toBe(true);
    expect(sameRequest(simple, withSimpleTie(null, { ...tie, new: '1@branch' }))).toBe(false);
    expect(sameRequest(null, simple)).toBe(false);
  });

  it('lets no coordinate into what the browser keeps', () => {
    const kept = JSON.stringify(withoutPositions({ ...simple, ties: [...simple.ties!, fix] }));
    expect(kept).not.toMatch(/500000|5100000|"800"/);
    expect(kept).toContain('3@branch');
  });

  it('names every tied station of a survey once', () => {
    const request = { ...simple, ties: [...simple.ties!, ...simple.ties!, fix] };
    expect(tiedStations(request, 'project')).toEqual(['12@north.system']);
    expect(tiedStations(request, 'new')).toEqual(['0@branch', '3@branch']);
  });

  it('puts a station pressed in the model into the tie at hand, and changes no other', () => {
    expect(simpleTieOf(withStation(null, 0, 'project', '1@system'))).toEqual({ new: '', project: '1@system' });
    const two = { ...simple, ties: [...simple.ties!, fix] };
    const changed = withStation(two, 0, 'project', '1@system');
    expect(simpleTieOf({ ...changed, ties: [changed.ties![0]!] })).toEqual({ new: '0@branch', project: '1@system' });
    expect(changed.ties![1]).toBe(fix);
    // A position is given to a station of the new survey, so one of the project's is not taken there.
    expect(withStation(two, 1, 'project', '1@system').ties![1]).toBe(fix);
    expect(withStation(two, 1, 'new', '5@branch').ties![1]).toEqual({ ...fix, station: { side: 'new', name: '5@branch' } });
  });

  it('finds the tie a pressed station belongs in', () => {
    const two = { ...simple, ties: [fix, ...simple.ties!] };
    expect(tieFor(null, 0, 'project')).toBe(0);
    expect(tieFor(two, 0, 'new')).toBe(0);
    expect(tieFor(two, 0, 'project')).toBe(1);
    expect(tieFor(two, 1, 'project')).toBe(1);
    expect(tieFor({ ...simple, ties: [fix] }, 0, 'project')).toBe(1);
    expect(tieFor(simple, 7, 'new')).toBe(1);
  });
});
