// SPDX-License-Identifier: AGPL-3.0-or-later
import type { JoinRequest, JoinSide, JoinStationRef, JoinTie } from '../../../api/hooks.ts';

/**
 * What a join asks for, as the page edits it. There is one document for the short and the full
 * form, and no edit here builds one from scratch out of what a form shows: each starts from the
 * document as it stands and changes one member, so a member a form does not show, or one this
 * client was not built with, comes back to the server as it was.
 */

export const EMPTY_JOIN_REQUEST: JoinRequest = { version: 1, nest: false, sketches: true };

/** The two stations of the one tie the short form shows; an empty name is one not chosen yet. */
export type SimpleTie = Record<JoinSide, string>;

export const equateOf = (tie: SimpleTie): JoinTie => ({
  kind: 'equate',
  stations: [
    { side: 'new', name: tie.new },
    { side: 'project', name: tie.project },
  ],
});

/** Whether a member says nothing: SilexGIS chooses. */
const unsaid = (value: unknown) => value === null || value === undefined || (Array.isArray(value) && value.length === 0);

/** The members the short form leaves alone, with the one value of each it can stand for. */
const SHORT_FORM_LEAVES: Readonly<Record<string, (value: unknown) => boolean>> = {
  version: (value) => value === EMPTY_JOIN_REQUEST.version,
  nest: (value) => value === false || unsaid(value),
  sketches: (value) => value === true || unsaid(value),
  // Shown by the short form; looked at apart.
  ties: () => true,
};

/** The one tie of a request with two stations, one of each survey; null for any other. */
export function simpleTieOf(request: JoinRequest | null): SimpleTie | null {
  const ties = request?.ties ?? [];
  const stations = ties.length === 1 && ties[0]!.kind === 'equate' ? (ties[0]!.stations ?? []) : [];
  const of = (side: JoinSide) => stations.filter((station) => station.side === side).map((station) => station.name);
  const [added, project] = [of('new'), of('project')];
  return stations.length === 2 && added.length === 1 && project.length === 1 ? { new: added[0]!, project: project[0]! } : null;
}

/**
 * Whether the short form can show the whole of a request: no tie yet or the one it edits, and every
 * other member left to SilexGIS. A member this client does not know counts as something said.
 */
export function fitsSimple(request: JoinRequest | null): boolean {
  if (request === null) {
    return true;
  }
  const others = Object.entries(request).every(([member, value]) => (SHORT_FORM_LEAVES[member] ?? unsaid)(value));
  return others && (unsaid(request.ties) || simpleTieOf(request) !== null);
}

/**
 * The request with one tie naming this station for one of the two surveys: in place of the first one
 * it named there, or added when it named none. A tie that is not there yet is made.
 */
export function withStation(request: JoinRequest | null, index: number, side: JoinSide, name: string): JoinRequest {
  const base = request ?? EMPTY_JOIN_REQUEST;
  const ties = base.ties ?? [];
  const tie = ties[index];
  if (tie === undefined) {
    return { ...base, ties: [...ties, equateOf({ new: '', project: '', [side]: name })] };
  }
  return { ...base, ties: ties.map((each, at) => (at === index ? tieWithStation(tie, side, name) : each)) };
}

/**
 * Which tie a station pressed in the model goes into: the one at hand, unless that one is a fixed
 * point and the station is the project's, which has no place in it. Then it is the first tie of
 * stations, or a new one.
 */
export function tieFor(request: JoinRequest | null, atHand: number, side: JoinSide): number {
  const ties = request?.ties ?? [];
  if (ties[atHand] === undefined || ties[atHand].kind === 'equate' || side === 'new') {
    return Math.min(atHand, ties.length);
  }
  const equate = ties.findIndex((tie) => tie.kind === 'equate');
  return equate < 0 ? ties.length : equate;
}

function tieWithStation(tie: JoinTie, side: JoinSide, name: string): JoinTie {
  if (tie.kind === 'fix') {
    // A position is given to a station of the new survey only.
    return side === 'new' ? { ...tie, station: { side, name } } : tie;
  }
  const stations = tie.stations ?? [];
  const first = stations.findIndex((station) => station.side === side);
  return {
    ...tie,
    stations: first < 0 ? [...stations, { side, name }] : stations.map((station, at) => (at === first ? { side, name } : station)),
  };
}

/** The request with its one tie made of these two stations, and everything else as it was. */
export const withSimpleTie = (request: JoinRequest | null, tie: SimpleTie): JoinRequest => ({
  ...(request ?? EMPTY_JOIN_REQUEST),
  ties: [equateOf(tie)],
});

/** The request without the coordinates typed into it: what may be kept in the browser. */
export const withoutPositions = (request: JoinRequest): JoinRequest => ({
  ...request,
  ties: request.ties?.map((tie) => (tie.kind === 'fix' ? { ...tie, x: '', y: '', z: '' } : tie)) ?? request.ties,
});

/** Whether two requests ask for the same: a member left out, null and an empty list say the same. */
export const sameRequest = (a: JoinRequest | null, b: JoinRequest | null): boolean => plain(a) === plain(b);

const plain = (request: JoinRequest | null) =>
  JSON.stringify(request, (_, value: unknown) =>
    value !== null && typeof value === 'object' && !Array.isArray(value)
      ? Object.fromEntries(
          Object.entries(value)
            .filter(([, member]) => !unsaid(member))
            .sort(([one], [other]) => (one < other ? -1 : 1)),
        )
      : value,
  );

/** The stations of one survey a request ties, each once. */
export function tiedStations(request: JoinRequest | null, side: JoinSide): string[] {
  const all = (request?.ties ?? []).flatMap((tie): JoinStationRef[] => [...(tie.stations ?? []), ...(tie.station ? [tie.station] : [])]);
  return [...new Set(all.filter((station) => station.side === side && station.name !== '').map((station) => station.name))];
}
