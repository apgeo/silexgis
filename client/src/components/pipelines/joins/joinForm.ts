// SPDX-License-Identifier: AGPL-3.0-or-later
import type { JoinRequest, JoinTie } from '../../../api/hooks.ts';

/**
 * The form a request must have before the server keeps it, asked here as it is typed. The server
 * asks it again and has the last word; what this spares is a change that travels only to be refused.
 */

export const MAX_TIES = 20;
export const MAX_STATIONS_OF_A_TIE = 10;
export const MAX_MAPS = 20;
export const MAX_COMMENT_LENGTH = 200;
const MAX_FOLDER_LENGTH = 300;
const MAX_NAME_LENGTH = 200;

/** What is asked of a field that is not right: the tail of its sentence's key. */
export type FormProblem = 'ties' | 'tooManyTies' | 'stations' | 'station' | 'cs' | 'number' | 'declination' | 'folder' | 'map' | 'tooManyMaps' | 'comment' | 'commentEnd';

/** The number the sentence of a problem is said with. */
export const PROBLEM_MAX: Partial<Record<FormProblem, number>> = {
  tooManyTies: MAX_TIES,
  tooManyMaps: MAX_MAPS,
  comment: MAX_COMMENT_LENGTH,
};

/** A number as it may be written into a file: digits, at most one point, no thousands sign, no exponent. */
export const isNumber = (text: string | null | undefined): boolean => /^-?\d{1,8}(\.\d{1,4})?$/.test(text ?? '');

const NAMED_SYSTEMS = ['lat-long', 'long-lat', 'etrs', 'eur79z30', 'jtsk', 'ijtsk', 'jtsk03', 'ijtsk03', 's-merc'];

/** Whether Therion knows a coordinate system of this name. */
export function isKnownSystem(name: string | null | undefined): boolean {
  if (!name || name.length > 20) {
    return false;
  }
  if (NAMED_SYSTEMS.includes(name.toLowerCase()) || /^(EPSG|ESRI):[1-9]\d{0,5}$/i.test(name) || /^OSGB:[HNOST][A-HJ-Z]$/i.test(name)) {
    return true;
  }
  const zone = /^(UTM|ETRS)([1-9]\d?)([NS])?$/i.exec(name);
  if (zone === null) {
    return false;
  }
  const number = Number(zone[2]);
  return zone[1]!.toUpperCase() === 'UTM' ? number <= 60 : number >= 28 && number <= 37 && zone[3] === undefined;
}

// Control characters and the two separators that end a line without being one of them.
// oxlint-disable-next-line no-control-regex
const NOT_ONE_LINE = /[\u0000-\u001f\u007f-\u009f\u2028\u2029]/;

// Therion asks the last character of a line that is ASCII and no blank whether the line goes on.
const GOES_ON = /\\[^!-\u007f]*$/;

const isNewName = (name: string): boolean =>
  name.length > 0 &&
  name.length <= MAX_NAME_LENGTH &&
  !/^[. -]/.test(name) &&
  !/[. ]$/.test(name) &&
  !/[\\/:*?"<>|#]/.test(name) &&
  !NOT_ONE_LINE.test(name) &&
  !/^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$/i.test(name);

/** A folder new files may be put into; the empty text is the top of the repository. */
export const isFolder = (folder: string): boolean => folder === '' || (folder.length <= MAX_FOLDER_LENGTH && folder.split('/').every(isNewName));

/** What is wrong with a request's form, by the field, as the server names the fields; empty when it can be sent. */
export function formProblems(request: JoinRequest): Record<string, FormProblem> {
  const problems: Record<string, FormProblem> = {};
  const ties = request.ties ?? [];
  if (ties.length === 0 && request.ownFixes !== 'keep') {
    problems.ties = 'ties';
  } else if (ties.length > MAX_TIES) {
    problems.ties = 'tooManyTies';
  }
  ties.forEach((tie, index) => Object.assign(problems, tieProblems(tie, `ties[${index}]`)));

  if (request.folder != null && !isFolder(request.folder)) {
    problems.folder = 'folder';
  }
  if (request.coordinateSystem != null && (!isKnownSystem(request.coordinateSystem) || request.ownFixes !== 'keep')) {
    problems.coordinateSystem = 'cs';
  }
  if (request.declination != null && (!isNumber(request.declination) || Math.abs(Number(request.declination)) > 180)) {
    problems.declination = 'declination';
  }
  const maps = request.maps ?? [];
  if (maps.length > MAX_MAPS) {
    problems.maps = 'tooManyMaps';
  }
  maps.forEach((map, index) => {
    if (map.map === '' || map.into === '') {
      problems[`maps[${index}]`] = 'map';
    }
  });
  if (request.comment != null && (request.comment.length > MAX_COMMENT_LENGTH || NOT_ONE_LINE.test(request.comment))) {
    problems.comment = 'comment';
  } else if (request.comment && GOES_ON.test(request.comment)) {
    // The comment would take the line below it with it.
    problems.comment = 'commentEnd';
  }
  return problems;
}

function tieProblems(tie: JoinTie, field: string): Record<string, FormProblem> {
  if (tie.kind === 'equate') {
    const stations = tie.stations ?? [];
    const names = stations.map((station) => `${station.side} ${station.name}`);
    const right =
      stations.length <= MAX_STATIONS_OF_A_TIE &&
      stations.every((station) => station.name !== '') &&
      new Set(names).size === names.length &&
      ['new', 'project'].every((side) => stations.some((station) => station.side === side));
    return right ? {} : { [`${field}.stations`]: 'stations' };
  }
  const problems: Record<string, FormProblem> = {};
  if ((tie.station?.name ?? '') === '') {
    problems[`${field}.station`] = 'station';
  }
  if (!isKnownSystem(tie.cs)) {
    problems[`${field}.cs`] = 'cs';
  }
  for (const axis of ['x', 'y', 'z'] as const) {
    if (!isNumber(tie[axis])) {
      problems[`${field}.${axis}`] = 'number';
    }
  }
  return problems;
}

/** Whether a request can be sent as it stands. */
export const isSendable = (request: JoinRequest): boolean => Object.keys(formProblems(request)).length === 0;
