// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Therion `.lox` files written by a test, from surveys, stations and shots it invents.
 *
 * A compiled Therion model is a run of chunks, each a header of four little-endian 32-bit numbers —
 * the chunk's type, the bytes its records take, how many records, the bytes of its data block —
 * then the records, then the data block, where the records' strings are kept. Strings are UTF-8,
 * addressed by their offset in the block and their size counting a terminating NUL; an empty string
 * is offset 0, size 0. Only the three chunks a survey's line work needs are written: surveys,
 * stations and shots. The one survey that is its own parent is the file's root.
 */

export interface LoxSurvey {
  id: number;
  name: string;
  /** The survey it lies in; its own id for the root. */
  parent: number;
}

export interface LoxStation {
  id: number;
  survey: number;
  /** Empty: a station with no name, which the readers call by its id. */
  name: string;
  /** 1 surface, 2 entrance, 4 fixed. */
  flags?: number;
  comment?: string;
  x: number;
  y: number;
  z: number;
}

export interface LoxShot {
  from: number;
  to: number;
  /** 0 a passage leg; 16 a splay. */
  flags?: number;
  survey: number;
}

/** Strings laid out one after another in a chunk's data block. */
class DataBlock {
  private readonly parts: Buffer[] = [];
  private size = 0;

  /** Where the string is kept and how many bytes it takes with its NUL; 0, 0 for an empty one. */
  add(text: string): [number, number] {
    if (text.length === 0) {
      return [0, 0];
    }
    const bytes = Buffer.concat([Buffer.from(text, 'utf8'), Buffer.from([0])]);
    const at = this.size;
    this.parts.push(bytes);
    this.size += bytes.length;
    return [at, bytes.length];
  }

  bytes(): Buffer {
    return Buffer.concat(this.parts);
  }
}

function chunk(type: number, recordSize: number, records: Buffer[], data: Buffer): Buffer {
  const header = Buffer.alloc(16);
  header.writeUInt32LE(type, 0);
  header.writeUInt32LE(recordSize * records.length, 4);
  header.writeUInt32LE(records.length, 8);
  header.writeUInt32LE(data.length, 12);
  return Buffer.concat([header, ...records, data]);
}

/** The bytes of a `.lox` file holding these surveys, stations and shots. */
export function loxFile(model: {
  surveys: readonly LoxSurvey[];
  stations: readonly LoxStation[];
  shots: readonly LoxShot[];
}): Buffer {
  const surveyData = new DataBlock();
  const surveys = model.surveys.map((survey) => {
    const record = Buffer.alloc(24);
    const [namePos, nameSize] = surveyData.add(survey.name);
    record.writeUInt32LE(survey.id, 0);
    record.writeUInt32LE(namePos, 4);
    record.writeUInt32LE(nameSize, 8);
    record.writeUInt32LE(survey.parent, 12);
    // No title: offset and size 0.
    return record;
  });

  const stationData = new DataBlock();
  const stations = model.stations.map((station) => {
    const record = Buffer.alloc(52);
    const [namePos, nameSize] = stationData.add(station.name);
    const [commentPos, commentSize] = stationData.add(station.comment ?? '');
    record.writeUInt32LE(station.id, 0);
    record.writeUInt32LE(station.survey, 4);
    record.writeUInt32LE(namePos, 8);
    record.writeUInt32LE(nameSize, 12);
    record.writeUInt32LE(commentPos, 16);
    record.writeUInt32LE(commentSize, 20);
    record.writeUInt32LE(station.flags ?? 0, 24);
    record.writeDoubleLE(station.x, 28);
    record.writeDoubleLE(station.y, 36);
    record.writeDoubleLE(station.z, 44);
    return record;
  });

  const shots = model.shots.map((shot) => {
    const record = Buffer.alloc(92);
    record.writeUInt32LE(shot.from, 0);
    record.writeUInt32LE(shot.to, 4);
    // Eight numbers of passage dimensions at the two ends, all left at zero.
    record.writeUInt32LE(shot.flags ?? 0, 72);
    // No cross-section shape.
    record.writeUInt32LE(0, 76);
    record.writeUInt32LE(shot.survey, 80);
    record.writeDoubleLE(0, 84);
    return record;
  });

  return Buffer.concat([
    chunk(1, 24, surveys, surveyData.bytes()),
    chunk(2, 52, stations, stationData.bytes()),
    chunk(3, 92, shots, Buffer.alloc(0)),
  ]);
}

/**
 * An invented cave in which every awkward naming case a reader has to get right occurs once.
 *
 * - The root survey has a name, which neither viewer puts in a station's path.
 * - Surveys three deep below the root.
 * - Two surveys each hold a station `1`.
 * - A station name holding a full stop, and one with a letter outside ASCII.
 * - A station with no name, at the far end of the one splay.
 * - One station flagged as an entrance.
 * - Coordinates far from zero, as a projected grid gives them.
 *
 * Not among them: a survey with an empty name inside the tree. The embedded viewer does not open
 * such a file at all, so there is nothing to compare it with.
 */
export function inventedLox(): Buffer {
  const E = 500_000;
  const N = 400_000;
  return loxFile({
    surveys: [
      { id: 0, name: 'pestera_inventata', parent: 0 },
      { id: 1, name: 'sus', parent: 0 },
      { id: 2, name: 'jos', parent: 0 },
      { id: 3, name: 'mijloc', parent: 2 },
      { id: 4, name: 'adanc', parent: 3 },
    ],
    stations: [
      { id: 0, survey: 1, name: '1', flags: 2, x: E, y: N, z: 1000 },
      { id: 1, survey: 1, name: '2', x: E + 10.25, y: N + 2.5, z: 998.4 },
      { id: 2, survey: 1, name: '2.1', x: E + 18.5, y: N + 8.75, z: 995.1 },
      { id: 3, survey: 1, name: '3', x: E + 6.5, y: N + 14.25, z: 997.2 },
      { id: 4, survey: 2, name: '1', x: E + 12.125, y: N - 10.5, z: 990.3 },
      { id: 5, survey: 2, name: 'ș4', x: E + 20.75, y: N - 15.25, z: 985.6 },
      { id: 6, survey: 2, name: '8', x: E + 29.5, y: N - 9.125, z: 983.9 },
      { id: 7, survey: 3, name: '7', x: E + 25.25, y: N - 18.5, z: 980.2 },
      { id: 8, survey: 4, name: '5', x: E + 30.5, y: N - 20.25, z: 975.7 },
      { id: 9, survey: 4, name: '6', x: E + 40.125, y: N - 25.5, z: 970.4 },
      { id: 10, survey: 4, name: '9', x: E + 47.75, y: N - 31.25, z: 966.8 },
      { id: 11, survey: 4, name: '', x: E + 41.5, y: N - 27.75, z: 971.3 },
    ],
    shots: [
      { from: 0, to: 1, survey: 1 },
      { from: 1, to: 2, survey: 1 },
      { from: 1, to: 3, survey: 1 },
      { from: 0, to: 4, survey: 2 },
      { from: 4, to: 5, survey: 2 },
      { from: 5, to: 6, survey: 2 },
      { from: 5, to: 7, survey: 3 },
      { from: 7, to: 8, survey: 4 },
      { from: 8, to: 9, survey: 4 },
      { from: 9, to: 10, survey: 4 },
      { from: 9, to: 11, flags: 16, survey: 4 },
    ],
  });
}
