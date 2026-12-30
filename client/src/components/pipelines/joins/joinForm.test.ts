// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import type { JoinRequest } from '../../../api/hooks.ts';
import {
  MAX_COMMENT_LENGTH,
  MAX_MAPS,
  MAX_STATIONS_OF_A_TIE,
  MAX_TIES,
  formProblems,
  isFolder,
  isKnownSystem,
  isNumber,
  isSendable,
} from './joinForm.ts';
import { EMPTY_JOIN_REQUEST, withSimpleTie } from './joinRequest.ts';

const rules = readFileSync(path.resolve(process.cwd(), '../server/src/SilexGis.Domain/Pipelines/Joins/JoinRequestRules.cs'), 'utf8');
const limit = (name: string) => Number(new RegExp(`const int ${name} = (\\d+);`).exec(rules)?.[1]);

const simple = withSimpleTie(null, { new: '0@branch', project: '12@north' });
const fix = { kind: 'fix', station: { side: 'new', name: '0@branch' }, cs: 'UTM34N', x: '500000.0', y: '5100000', z: '-3.25' };
const fields = (over: Partial<JoinRequest>) => Object.keys(formProblems({ ...simple, ...over }));

describe('the form of a request', () => {
  it("has the server's own limits", () => {
    expect([MAX_TIES, MAX_STATIONS_OF_A_TIE, MAX_MAPS, MAX_COMMENT_LENGTH]).toEqual(
      ['MaxTies', 'MaxStationsOfATie', 'MaxMaps', 'MaxCommentLength'].map(limit),
    );
  });

  it('takes a number only as a file may hold it', () => {
    for (const right of ['0', '-4.5', '12345678.1234']) expect(isNumber(right), right).toBe(true);
    for (const wrong of ['', '4,5', '1e3', '+4', '123456789', '1.23456', '5.', '.5', '5\n', null]) expect(isNumber(wrong), String(wrong)).toBe(false);
  });

  it('takes the coordinate systems Therion knows, and nothing that could be a line of its own', () => {
    for (const right of ['UTM34N', 'utm1', 'lat-long', 'EPSG:3844', 'ETRS28', 'ETRS', 'S-MERC', 'OSGB:SK']) expect(isKnownSystem(right), right).toBe(true);
    for (const wrong of ['', 'UTM0', 'UTM61', 'ETRS27', 'ETRS30N', 'EPSG:0', 'EPSG:1234567', 'UTM34N\nfix 1 0 0 0', 'WGS84']) {
      expect(isKnownSystem(wrong), wrong).toBe(false);
    }
  });

  it('takes a folder every system can hold, inside the repository', () => {
    for (const right of ['', 'surveys', 'surveys/2026', 'ghețar/nord']) expect(isFolder(right), right).toBe(true);
    for (const wrong of ['/', '../x', 'a//b', '.git', 'a/.b', 'a.', 'a ', '-a', 'con', 'a/nul.th', 'a:b', 'a\\b', 'a#b']) expect(isFolder(wrong), wrong).toBe(false);
  });

  it('is right for a tie of two stations, for a fixed point, and for own points kept without any tie', () => {
    expect(isSendable(simple)).toBe(true);
    expect(isSendable({ ...simple, ties: [...simple.ties!, fix] })).toBe(true);
    expect(isSendable({ ...EMPTY_JOIN_REQUEST, ownFixes: 'keep', coordinateSystem: 'UTM34N' })).toBe(true);
  });

  it('names the field that is not right', () => {
    expect(fields({ ties: [] })).toEqual(['ties']);
    expect(fields({ ties: withSimpleTie(null, { new: '0@branch', project: '' }).ties })).toEqual(['ties[0].stations']);
    expect(fields({ ties: [simple.ties![0]!, { ...fix, x: '1,5', cs: '' }] })).toEqual(['ties[1].cs', 'ties[1].x']);
    expect(fields({ ties: [{ ...fix, station: { side: 'new', name: '' } }] })).toEqual(['ties[0].station']);
    expect(fields({ folder: '../x' })).toEqual(['folder']);
    expect(fields({ coordinateSystem: 'UTM34N' })).toEqual(['coordinateSystem']);
    expect(fields({ declination: '181' })).toEqual(['declination']);
    expect(fields({ maps: [{ map: 'a', into: '' }] })).toEqual(['maps[0]']);
    expect(fields({ comment: 'two\nlines' })).toEqual(['comment']);
    expect(fields({ comment: 'x'.repeat(201) })).toEqual(['comment']);
  });

  it('refuses a comment whose last sign would take the next line with it', () => {
    for (const wrong of ['ends so \\', 'ends so \\  ', 'ends so \\é', '\\']) expect(formProblems({ ...simple, comment: wrong }), wrong).toEqual({ comment: 'commentEnd' });
    for (const right of ['', 'a\\b', 'é', 'ends so \\.']) expect(formProblems({ ...simple, comment: right }), right).toEqual({});
    // The server asks the same of it.
    expect(rules).toContain('TherionStatements.GoesOn(comment)');
  });

  it('refuses a tie that names a station twice, or only one of the surveys', () => {
    const [a, b] = simple.ties![0]!.stations!;
    expect(fields({ ties: [{ kind: 'equate', stations: [a!, b!, a!] }] })).toEqual(['ties[0].stations']);
    expect(fields({ ties: [{ kind: 'equate', stations: [a!, { side: 'new', name: '1@branch' }] }] })).toEqual(['ties[0].stations']);
  });
});
