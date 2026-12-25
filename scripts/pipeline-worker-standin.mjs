// SPDX-License-Identifier: AGPL-3.0-or-later

// A stand-in for the server's half of the build workers' protocol, for scripts/pipeline-worker-check.mjs:
// it gives a real worker, in its real containers, tasks to run, and writes down everything it is told.
//
// It holds every message it is sent to the protocol's own schemas — the file the server's tests write
// from the code and fail on when it differs — and every message it answers too, so it cannot drift from
// the protocol unseen; the recorded conversations are played against it in its test. What a message
// breaks beyond its schema (an upload that is not what its header says, a result naming a file that never
// came, a word about a task that was taken away) goes on a list the check reads: `problems`.
//
// It is a program for a test and trusts what steers it. It is never started on anything but an
// invented project, and keeps the token it expects as a hash.
//
//   node pipeline-worker-standin.mjs    the program, set up by variables (see the end of the file):
//                                       the protocol on one port, what steers it on another

import { createHash, randomBytes, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { resolve } from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';

export const BASE_PATH = '/api/v1/pipeline-workers';

const MAX_MESSAGE_BYTES = 256 * 1024;
const MAX_COMPLETE_BYTES = 2 * 1024 * 1024;

// The names the engine reads from a step's outputs itself; none may be uploaded over.
const ENGINE_FILES = /^(result|resources|progress)\.json(\.part)?$/i;

const sha256 = (bytes) => createHash('sha256').update(bytes).digest('hex');
const pause = (ms) => new Promise((done) => setTimeout(done, ms));

// ---------------------------------------------------------------------------------------------
// The schemas: as much of JSON Schema as the protocol's use, and no keyword passed over unseen.

const SAYS_NOTHING = new Set(['$schema', '$id', '$defs', 'title', 'description']);

function typeOf(value) {
  if (value === null) return 'null';
  if (Array.isArray(value)) return 'array';
  return Number.isInteger(value) ? 'integer' : typeof value;
}

const isType = (value, name) => typeOf(value) === name || (name === 'number' && typeOf(value) === 'integer');

function definition(root, reference) {
  const defs = Object.entries(root.$defs ?? {});
  const found = defs.find(([name, schema]) => reference === `#/$defs/${name}` || schema.$id === reference);
  if (!found) throw new Error(`the schema refers to ${reference}, which it does not define`);
  // A schema with an id of its own is a root of its own: its references are to its own definitions.
  return { schema: found[1], root: found[1].$id ? found[1] : root };
}

/** What in `value` breaks `schema`, as a list of sentences; empty when nothing does. */
export function violations(schema, value, root = schema, at = '$') {
  const found = [];
  const say = (what) => found.push(`${at}: ${what}`);
  const type = typeOf(value);
  for (const [keyword, rule] of Object.entries(schema)) {
    if (SAYS_NOTHING.has(keyword)) continue;
    switch (keyword) {
      case '$ref': {
        const target = definition(root, rule);
        found.push(...violations(target.schema, value, target.root, at));
        break;
      }
      case 'type':
        if (![rule].flat().some((name) => isType(value, name))) say(`is ${type}, not ${[rule].flat().join(' or ')}`);
        break;
      case 'const':
        if (JSON.stringify(value) !== JSON.stringify(rule)) say(`is not ${JSON.stringify(rule)}`);
        break;
      case 'enum':
        if (!rule.some((one) => JSON.stringify(one) === JSON.stringify(value))) say(`is none of ${JSON.stringify(rule)}`);
        break;
      case 'anyOf':
        if (!rule.some((one) => violations(one, value, root, at).length === 0)) say('fits none of the forms it may have');
        break;
      case 'required':
        if (type === 'object') for (const name of rule) if (!Object.hasOwn(value, name)) say(`has no ${name}`);
        break;
      case 'properties':
        if (type === 'object') {
          for (const [name, one] of Object.entries(rule)) {
            if (Object.hasOwn(value, name)) found.push(...violations(one, value[name], root, `${at}.${name}`));
          }
        }
        break;
      case 'additionalProperties':
        if (rule !== false) throw new Error('only additionalProperties: false is understood');
        if (type === 'object') for (const name of Object.keys(value)) if (!Object.hasOwn(schema.properties ?? {}, name)) say(`has ${name}, which it may not`);
        break;
      case 'items':
        if (type === 'array') value.forEach((one, i) => found.push(...violations(rule, one, root, `${at}[${i}]`)));
        break;
      case 'minItems':
        if (type === 'array' && value.length < rule) say(`has fewer than ${rule} items`);
        break;
      case 'maxItems':
        if (type === 'array' && value.length > rule) say(`has more than ${rule} items`);
        break;
      case 'uniqueItems':
        if (rule && type === 'array' && new Set(value.map((one) => JSON.stringify(one))).size !== value.length) say('repeats an item');
        break;
      // Lengths are counted in characters, as the server's validator counts them.
      case 'minLength':
        if (type === 'string' && [...value].length < rule) say(`is shorter than ${rule}`);
        break;
      case 'maxLength':
        if (type === 'string' && [...value].length > rule) say(`is longer than ${rule}`);
        break;
      case 'pattern':
        if (type === 'string' && !new RegExp(rule, 'u').test(value)) say(`does not fit ${rule}`);
        break;
      case 'minimum':
        if (typeof value === 'number' && value < rule) say(`is less than ${rule}`);
        break;
      case 'maximum':
        if (typeof value === 'number' && value > rule) say(`is more than ${rule}`);
        break;
      case 'format':
        if (rule !== 'uuid') throw new Error(`the format ${rule} is not understood`);
        if (type === 'string' && !/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value)) say('is no uuid');
        break;
      default:
        throw new Error(`the schema keyword ${keyword} is not understood`);
    }
  }
  return found;
}

// ---------------------------------------------------------------------------------------------
// What a worker is offered.

/** Why a worker that said this of itself is offered nothing, as an installation that vouched for it answers; null when it is. */
export function refusalOf(announcement, stepType) {
  const { runner, steps, capabilities } = announcement;
  if (!capabilities.includes('therion')) return 'capability_not_allowed';
  if (!steps.some((s) => s.type === stepType)) return 'step_type_not_announced';
  return runner.confined && runner.networkIsolation ? null : 'sandbox_unmet';
}

/** Whether `path` is a file's place below a step's outputs folder, written in the one form it may have. */
export function isOutputPath(path) {
  if (!path || path.length > 260 || /[\\\0]/.test(path) || path.startsWith('/')) return false;
  const parts = path.split('/');
  return parts.every((p) => p !== '' && p !== '.' && p !== '..') && !ENGINE_FILES.test(parts[0]);
}

// ---------------------------------------------------------------------------------------------
// The server's half.

/**
 * @param {object} options
 * @param {Record<string, object>} options.schemas the messages' schemas, by name
 * @param {string} options.tokenSha256 the hash of the one token that is accepted
 * @param {string} options.stepType the step it has work of, as the server names it today
 * @param {number} [options.leaseSeconds] how long a claimed task stays its worker's without a word
 * @param {number} [options.heartbeatSeconds] what a worker is told to keep
 * @param {number} [options.claimHoldSeconds] the longest a claim is held open
 * @param {(kind: string) => string} [options.mint] makes a task's id and lease, for a test
 */
export function createStandIn({ schemas, tokenSha256, stepType, leaseSeconds = 60, heartbeatSeconds = 10, claimHoldSeconds = 20, mint }) {
  const made = mint ?? ((kind) => (kind === 'lease' ? randomBytes(32).toString('base64url') : randomUUID()));
  const state = {
    /** False: whatever comes in is left without an answer. */
    answering: true,
    tasks: [],
    problems: [],
    calls: [],
    /** The addresses that ever opened a connection, whatever they then said. */
    addresses: new Set(),
    announcements: [],
  };
  const unanswered = new Set();

  const problem = (what) => state.problems.push(what);
  const at = () => Date.now();

  /** Ends the hold of a worker that went quiet for its lease, as the server's clock would. */
  function expire(task) {
    if (task.state === 'claimed' && at() > task.leaseUntil) {
      task.state = 'closed';
      task.closedAs = 'expired';
    }
  }

  function answer(res, status, schema, body) {
    if (body === undefined) {
      res.writeHead(status).end();
      return;
    }

    const wrong = violations(schemas[schema], body);
    if (wrong.length > 0) throw new Error(`the stand-in's own ${schema} breaks its schema: ${wrong.join('; ')}`);
    res.writeHead(status, { 'content-type': 'application/json' }).end(JSON.stringify(body));
  }

  function refuse(res, status, code, more = {}) {
    res.writeHead(status, { 'content-type': 'application/problem+json' }).end(JSON.stringify({ title: code, status, code: `pipeline_worker.${code}`, ...more }));
  }

  async function bodyOf(req, most) {
    const pieces = [];
    let length = 0;
    for await (const piece of req) {
      length += piece.length;
      if (length > most) return null;
      pieces.push(piece);
    }
    return Buffer.concat(pieces);
  }

  /** A message read and held to its schema; null when it was refused. */
  async function messageOf(req, res, schema, most = MAX_MESSAGE_BYTES) {
    const bytes = await bodyOf(req, most);
    let message = null;
    let wrong;
    try {
      message = bytes === null ? null : JSON.parse(bytes.toString('utf8'));
      wrong = bytes === null ? [`is larger than ${most} bytes`] : violations(schemas[schema], message);
    } catch (e) {
      wrong = [e.message];
    }
    if (wrong.length > 0) {
      problem(`a ${schema} that is none: ${wrong.slice(0, 5).join('; ')}`);
      refuse(res, 400, 'invalid_message');
      return null;
    }
    if (message.protocol !== 1) {
      refuse(res, 400, 'protocol_unsupported', { protocolMin: 1, protocolMax: 1 });
      return null;
    }
    return message;
  }

  function hello(res, said) {
    const reason = refusalOf(said, stepType);
    state.announcements.push({ at: at(), ...said });
    answer(res, 200, 'hello-answer', {
      protocol: 1,
      protocolMin: 1,
      protocolMax: 1,
      server: 'SilexGIS stand-in',
      worker: { name: 'invented-box', capabilities: ['therion'], maxConcurrent: 2, onDemand: said.once ?? false },
      offers: said.capabilities.map((capability) => (reason ? { capability, offered: false, reason } : { capability, offered: true })),
      leaseSeconds,
      heartbeatSeconds,
      claimHoldSeconds,
    });
  }

  const offeredTo = (once) => state.tasks.filter((t) => t.state === 'offered' && (t.for === 'any' || t.for === (once ? 'once' : 'service')));

  async function claim(req, res, said) {
    const until = at() + Math.min(said.waitSeconds, claimHoldSeconds) * 1000;
    const refused = refusalOf(said, stepType);
    let gone = false;
    res.on('close', () => { gone = true; });
    for (;;) {
      const [task] = refused || gone ? [] : offeredTo(said.once ?? false);
      if (task) {
        task.state = 'claimed';
        task.lease = made('lease');
        task.leaseUntil = at() + task.leaseSeconds * 1000;
        task.claimedAt = at();
        task.from = req.socket.remoteAddress;
        answer(res, 200, 'claim-answer', {
          protocol: 1,
          task: {
            id: task.id,
            lease: task.lease,
            leaseSeconds: task.leaseSeconds,
            heartbeatSeconds: task.heartbeatSeconds,
            capability: 'therion',
            stepType: task.request.type,
            request: task.request,
            inputs: task.inputs.map(({ port, path, bytes }) => ({ port, path: `in/${port}/${path}`, sha256: sha256(bytes), bytes: bytes.length })),
          },
        });
        return;
      }
      if (gone) return;
      if (at() >= until) {
        res.writeHead(204).end();
        return;
      }
      await pause(100);
    }
  }

  async function heartbeat(req, res, task) {
    const said = await messageOf(req, res, 'heartbeat', 128 * 1024);
    if (!said) return;
    task.phases.push(said.phase);
    if (task.heartbeats === 'silent' && said.phase !== 'fetching') {
      unanswered.add(res);
      return;
    }

    if (said.log) {
      const text = said.log.parts.map((p) => p.text).join('');
      const bytes = Buffer.from(text, 'utf8');
      if (said.log.offset > task.log.length) problem(`task ${task.name}: a piece of log at ${said.log.offset}, with ${task.log.length} bytes there`);
      const isNew = bytes.subarray(Math.max(0, task.log.length - said.log.offset));
      task.log = Buffer.concat([task.log, isNew]);
    }

    if (task.heartbeats === 'cancel' && said.phase === 'running') {
      task.state = 'closed';
      task.closedAs = 'cancelled';
      answer(res, 200, 'heartbeat-answer', { protocol: 1, action: 'cancel', reason: 'cancelled' });
      return;
    }

    task.leaseUntil = at() + task.leaseSeconds * 1000;
    answer(res, 200, 'heartbeat-answer', { protocol: 1, action: 'continue', leaseSeconds: task.leaseSeconds, logBytes: task.log.length });
  }

  async function upload(req, res, task, path) {
    const said = req.headers['x-content-sha256'];
    const length = Number(req.headers['content-length']);
    if (req.headers['content-length'] === undefined) {
      problem(`task ${task.name}: an upload that does not say its length`);
      refuse(res, 411, 'invalid_message');
      return;
    }
    if (!isOutputPath(path)) {
      problem(`task ${task.name}: an upload to ${JSON.stringify(path)}`);
      refuse(res, 400, 'output_refused');
      return;
    }
    const used = [...task.outputs].reduce((sum, [name, o]) => sum + (name === path ? 0 : o.bytes), 0);
    if (used + length > task.request.limits.maxOutputBytes) {
      refuse(res, 413, 'output_too_large');
      return;
    }
    const bytes = await bodyOf(req, length);
    if (bytes === null || bytes.length !== length || sha256(bytes) !== said) {
      problem(`task ${task.name}: ${path} did not arrive as its headers say`);
      refuse(res, 422, 'checksum_mismatch');
      return;
    }
    expire(task);
    if (task.state !== 'claimed') {
      refuse(res, 409, 'not_held');
      return;
    }
    task.outputs.set(path, { bytes: length, sha256: said, content: bytes });
    answer(res, 200, 'output-answer', { protocol: 1, path, sha256: said, bytes: length });
  }

  async function complete(req, res, task) {
    const said = await messageOf(req, res, 'complete', MAX_COMPLETE_BYTES);
    if (!said) return;
    // What the engine's reader would find: every file the result names is there and is what it says.
    for (const output of said.result?.outputs ?? []) {
      const there = task.outputs.get(output.path);
      if (!there) problem(`task ${task.name}: the result names ${output.path}, which was never uploaded`);
      else if (there.sha256 !== output.sha256 || there.bytes !== output.sizeBytes) problem(`task ${task.name}: ${output.path} is not what the result says`);
    }
    task.state = 'reported';
    task.complete = said;
    answer(res, 200, 'acknowledgement', { protocol: 1 });
  }

  async function fail(req, res, task) {
    const said = await messageOf(req, res, 'fail');
    if (!said) return;
    task.state = 'reported';
    task.fail = said;
    answer(res, 200, 'acknowledgement', { protocol: 1 });
  }

  async function aboutTask(req, res, id, rest, url) {
    const task = state.tasks.find((t) => t.id === id && t.lease);
    if (!task) {
      problem(`a word about the task ${id}, which nobody was given`);
      refuse(res, 404, 'task_not_found');
      return;
    }
    const wasClosed = task.state === 'closed';
    expire(task);
    if (req.headers['x-silexgis-lease'] !== task.lease) {
      problem(`task ${task.name}: a call with another lease`);
      refuse(res, 409, 'not_held');
      return;
    }
    if (task.state === 'reported' && rest === '/complete' && req.method === 'POST') {
      await bodyOf(req, MAX_COMPLETE_BYTES);
      answer(res, 200, 'acknowledgement', { protocol: 1 });
      return;
    }
    if (task.state !== 'claimed') {
      // The one that is told the task is gone is no fault of the worker's; one after it was told is.
      if (wasClosed && (task.closedAs === 'cancelled' || task.toldGone)) task.afterTheEnd.push(`${req.method} ${rest}`);
      task.toldGone = true;
      refuse(res, 409, 'not_held');
      return;
    }

    const input = /^\/inputs\/([0-9a-f]{64})$/.exec(rest);
    if (req.method === 'GET' && input) {
      const found = task.inputs.find((i) => sha256(i.bytes) === input[1]);
      if (!found) {
        problem(`task ${task.name}: a download of a file it does not list`);
        refuse(res, 404, 'input_not_listed');
        return;
      }
      res.writeHead(200, { 'content-type': 'application/octet-stream', 'content-length': found.bytes.length }).end(found.bytes);
      return;
    }
    if (req.method === 'POST' && rest === '/heartbeat') return heartbeat(req, res, task);
    if (req.method === 'PUT' && rest === '/outputs') return upload(req, res, task, url.searchParams.get('path'));
    if (req.method === 'POST' && rest === '/complete') return complete(req, res, task);
    if (req.method === 'POST' && rest === '/fail') return fail(req, res, task);
    problem(`a call the protocol does not have: ${req.method} ${url.pathname}`);
    refuse(res, 404, 'task_not_found');
  }

  /** The protocol's routes. */
  async function handle(req, res) {
    const url = new URL(req.url, 'http://standin');
    const route = url.pathname.startsWith(BASE_PATH) ? url.pathname.slice(BASE_PATH.length) : null;
    const call = { at: at(), method: req.method, path: url.pathname, from: req.socket.remoteAddress, status: null };
    state.calls.push(call);
    res.on('finish', () => { call.status = res.statusCode; });
    try {
      if (!state.answering) {
        unanswered.add(res);
        return;
      }
      if (route === null) {
        refuse(res, 404, 'task_not_found');
        return;
      }
      const token = /^Bearer (sgw_[A-Za-z0-9_-]+)$/.exec(req.headers.authorization ?? '')?.[1];
      if (!token || sha256(token) !== tokenSha256) {
        refuse(res, 401, 'unauthorized');
        return;
      }
      if (req.method === 'POST' && route === '/hello') {
        const said = await messageOf(req, res, 'hello');
        if (said) hello(res, said);
        return;
      }
      if (req.method === 'POST' && route === '/claim') {
        const said = await messageOf(req, res, 'claim');
        if (said) await claim(req, res, said);
        return;
      }
      if (req.method === 'GET' && route === '/waiting') {
        answer(res, 200, 'waiting-answer', { protocol: 1, waiting: [{ capability: 'therion', count: offeredTo(true).length }] });
        return;
      }
      const task = /^\/tasks\/([0-9a-f-]{36})(\/.*)$/.exec(route);
      if (task) {
        await aboutTask(req, res, task[1], task[2], url);
        return;
      }
      problem(`a call the protocol does not have: ${req.method} ${url.pathname}`);
      refuse(res, 404, 'task_not_found');
    } catch (e) {
      // The caller went away, or the stand-in is wrong; the second must not pass for the first.
      if (!req.destroyed || req.complete) problem(`the stand-in failed at ${req.method} ${url.pathname}: ${e.message}`);
      if (!res.headersSent) res.writeHead(500).end();
      else res.destroy();
    }
  }

  /**
   * Offers a task. `inputs` are `{ port, kind, path, bytes }`; `request` is the step's, without its
   * inputs and its attempt. `for` says who may have it: `service`, `once` or `any`; `heartbeats` how
   * the signs of life of its running step are met: `continue`, `cancel` or `silent`.
   */
  function offer(task) {
    const offered = {
      id: made('task'),
      name: task.name,
      for: task.for ?? 'any',
      state: 'offered',
      closedAs: null,
      heartbeats: task.heartbeats ?? 'continue',
      leaseSeconds: task.leaseSeconds ?? leaseSeconds,
      heartbeatSeconds: task.heartbeatSeconds ?? heartbeatSeconds,
      inputs: task.inputs,
      request: {
        ...task.request,
        attemptId: task.request.attemptId ?? randomUUID(),
        inputs: task.inputs.map(({ port, kind, path, bytes }) => ({ port, kind, path, sha256: sha256(bytes), sizeBytes: bytes.length })),
      },
      outputs: new Map(),
      phases: [],
      log: Buffer.alloc(0),
      complete: null,
      fail: null,
      afterTheEnd: [],
    };
    state.tasks.push(offered);
    return offered;
  }

  /** Answers again, or stops; whoever was left waiting meanwhile is cut off and asks again. */
  function setAnswering(answering) {
    state.answering = answering;
    if (answering) release();
  }

  function release() {
    for (const res of unanswered) res.destroy();
    unanswered.clear();
  }

  /** Everything the check asks of it, as plain JSON; a file's content only for the ones that are text and small. */
  function report() {
    for (const task of state.tasks) expire(task);
    return {
      now: at(),
      answering: state.answering,
      problems: state.problems,
      calls: state.calls,
      addresses: [...state.addresses],
      announcements: state.announcements,
      tasks: state.tasks.map(({ inputs, lease, outputs, log, request, ...task }) => ({
        ...task,
        attemptId: request.attemptId,
        lease: lease ?? null,
        log: log.toString('utf8'),
        outputs: Object.fromEntries([...outputs].map(([path, o]) => [path, {
          bytes: o.bytes, sha256: o.sha256, text: path === 'therion.log' ? o.content.toString('utf8') : undefined,
        }])),
      })),
    };
  }

  return { state, handle, offer, report, setAnswering, release };
}

/** What steers the stand-in, over HTTP: for the check on this machine, never on the network a worker is on. */
export function steering(standIn) {
  const read = async (req) => {
    const pieces = [];
    for await (const piece of req) pieces.push(piece);
    return JSON.parse(Buffer.concat(pieces).toString('utf8') || 'null');
  };
  return async (req, res) => {
    const say = (status, body) => res.writeHead(status, { 'content-type': 'application/json' }).end(JSON.stringify(body));
    try {
      const { pathname } = new URL(req.url, 'http://standin');
      const task = /^\/tasks\/([0-9a-f-]{36})$/.exec(pathname);
      if (req.method === 'GET' && pathname === '/state') say(200, standIn.report());
      else if (req.method === 'POST' && pathname === '/tasks') {
        const asked = await read(req);
        const offered = standIn.offer({ ...asked, inputs: asked.inputs.map((i) => ({ ...i, bytes: Buffer.from(i.bytes, 'base64') })) });
        say(200, { id: offered.id, attemptId: offered.request.attemptId });
      } else if (req.method === 'POST' && task) {
        const found = standIn.state.tasks.find((t) => t.id === task[1]);
        if (!found) return say(404, {});
        Object.assign(found, { heartbeats: (await read(req)).heartbeats });
        say(200, {});
      } else if (req.method === 'POST' && pathname === '/answering') {
        standIn.setAnswering((await read(req)).answering === true);
        say(200, {});
      } else say(404, {});
    } catch (e) {
      say(400, { error: e.message });
    }
  };
}

/** An HTTP server that notes who connects, before anything is said. */
export function protocolServer(standIn) {
  const server = createServer(standIn.handle);
  server.on('connection', (socket) => standIn.state.addresses.add((socket.remoteAddress ?? '').replace(/^::ffff:/, '')));
  // A request it leaves unanswered on purpose must not be answered by the server's own patience.
  server.requestTimeout = 0;
  return server;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const { STANDIN_SCHEMAS, STANDIN_TOKEN_SHA256, STANDIN_STEP_TYPE, STANDIN_LEASE, STANDIN_HEARTBEAT, STANDIN_HOLD, STANDIN_PORT = '8080', STANDIN_STEER_PORT = '8081' } = process.env;
  const standIn = createStandIn({
    schemas: JSON.parse(readFileSync(STANDIN_SCHEMAS, 'utf8')).schemas,
    tokenSha256: STANDIN_TOKEN_SHA256,
    stepType: STANDIN_STEP_TYPE,
    leaseSeconds: Number(STANDIN_LEASE ?? 60),
    heartbeatSeconds: Number(STANDIN_HEARTBEAT ?? 10),
    claimHoldSeconds: Number(STANDIN_HOLD ?? 20),
  });
  protocolServer(standIn).listen(Number(STANDIN_PORT));
  createServer(steering(standIn)).listen(Number(STANDIN_STEER_PORT));
  process.on('SIGTERM', () => process.exit(0));
}
