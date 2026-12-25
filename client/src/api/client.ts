// SPDX-License-Identifier: AGPL-3.0-or-later
import createClient from 'openapi-fetch';
import { tabId } from '../diagnostics/activity.ts';
import type { paths } from './schema';
import { userManager } from '../auth/auth.tsx';
import { renewSignIn } from '../auth/renewSignIn.ts';
import { signInLapsed } from '../auth/signInLapsed.ts';
import { recordBreadcrumb } from '../diagnostics/breadcrumbs.ts';
import i18n from '../i18n';
import { noteFailedResponse } from './errorReference.ts';

/** Thrown by the unwrap helpers so callers can react to the HTTP status / problem code. */
export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;

  /**
   * What the server wrote about this particular refusal, when it wrote anything.
   *
   * Kept because a few refusals are only useful in their own words — a layout the parser could
   * not read names the line that is wrong, and no wording this client holds could say that. Never
   * shown by default: a screen that has a phrase of its own for a code shows that phrase, and this
   * is for the cases where the server knows something the client cannot.
   */
  readonly detail?: string;

  /**
   * The refusal's own members, as the server wrote them.
   *
   * A few refusals carry a fact a screen has to act on rather than merely show — the identifier
   * of the document a duplicate upload collided with, say. That fact belongs here and not in
   * `detail`: the detail is a sentence written for a person to read, so recovering a value by
   * matching it out of that prose makes rewording or translating the sentence a silent break in
   * whatever was parsing it. Read through {@link member}, which is where the narrowing lives.
   */
  readonly problem?: Readonly<Record<string, unknown>>;

  /**
   * How long the server asked to be left alone before this request is made again, in
   * milliseconds — or undefined where it named no wait.
   *
   * A server that refuses for being asked too often usually says when to come back, in the
   * response's `Retry-After`. Asking again sooner is not merely wasted: each early attempt is
   * counted against the very allowance the refusal was about, so a client that ignores the number
   * keeps itself refused. Read once, where the response is in hand, by {@link retryAfterOf}.
   */
  readonly retryAfterMs?: number;

  constructor(
    status: number,
    code?: string,
    detail?: string,
    problem?: Record<string, unknown>,
    retryAfterMs?: number,
  ) {
    super(`API error ${status}${code ? ` (${code})` : ''}`);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.detail = detail;
    this.problem = problem;
    this.retryAfterMs = retryAfterMs;
  }

  /** One member of the refusal, when the server sent it and it is a string. */
  member(name: string): string | undefined {
    const value = this.problem?.[name];
    return typeof value === 'string' ? value : undefined;
  }
}

/** A lost-update / precondition conflict on a protected write (see the optimistic-concurrency contract). */
export function isConcurrencyConflict(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    (error.status === 412 || error.status === 428 || (error.code?.startsWith('concurrency.') ?? false))
  );
}

/**
 * Whether the database broke the request off for colliding with another transaction at the same
 * moment — a deadlock or a serialization failure. Nothing of it was saved and the identical request
 * sent again normally succeeds, so although the server answers it as a 409 (with a `Retry-After`),
 * it is a "later", never a "no".
 */
export function isTransientConflict(error: unknown): boolean {
  return error instanceof ApiError && error.status === 409 && error.code === 'concurrency.transaction_conflict';
}

/**
 * Whether the server has answered this request for good.
 *
 * A 4xx is an answer rather than a mishap: the identical request cannot produce anything else, so
 * nothing at all is gained by asking again. Rate limiting is the one client error that is not
 * settled — 429 clears by itself once the window rolls over — and a collision with another
 * transaction ({@link isTransientConflict}) is the other: the request was sound, its moment was
 * not. Network faults and 5xx are not
 * settled either; they are the ordinary consequence of a dropped connection or a server that is
 * coming back.
 *
 * <b>One home, because two different decisions turn on it and they must not disagree.</b> The
 * retry policy below reads it to decide whether to ask again, and a screen holding data from an
 * earlier read reads it to decide whether a failure is a blip to wait out or an answer to act on.
 * A page that stopped retrying while still telling its reader "it starts refreshing again by
 * itself as soon as it can" would be the application contradicting itself, over a table that will
 * never refresh — and the reader would be the person who has to act on the difference.
 */
export function isSettledRefusal(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    error.status >= 400 &&
    error.status < 500 &&
    error.status !== 429 &&
    !isTransientConflict(error)
  );
}

/**
 * How often a failed read is attempted again. A settled refusal is not attempted again at all —
 * the three default attempts would merely hold the screen in its loading state for the whole
 * 1s + 2s + 4s backoff before the failure finally becomes visible. Everything else keeps the
 * retries.
 */
export function retryQuery(failureCount: number, error: unknown): boolean {
  if (isSettledRefusal(error)) {
    return false;
  }
  return failureCount < 3;
}

/**
 * The longest wait a response is allowed to name. A header is text from the network: one that
 * said a day, by a misconfigured proxy or a clock that is wrong, would otherwise leave a screen
 * waiting on a request that looks in flight until somebody reloads it.
 */
export const RETRY_AFTER_CEILING_MS = 5 * 60_000;

/** A date as HTTP writes one: `Mon, 14 Sep 2026 12:00:45 GMT`. */
const HTTP_DATE = /^[A-Za-z]{3}, \d{2} [A-Za-z]{3} \d{4} \d{2}:\d{2}:\d{2} GMT$/;

/**
 * The wait a response names in its `Retry-After`, in milliseconds, or undefined where it names
 * none that can be read.
 *
 * The header has two spellings and both are in use: a whole number of seconds, which is what a
 * rate limiter writes, and a date, which is what a proxy in front of a server that is down for
 * maintenance tends to write. A date already past means "now". Anything else — an empty value, a
 * fraction, a negative number, words — is no wait at all rather than a guess, so the caller falls
 * back to its own pacing exactly as if the header were absent.
 */
export function retryAfterOf(
  response: { headers?: Pick<Headers, 'get'> },
  now = Date.now(),
): number | undefined {
  // The header list is asked for and not assumed: a reply that did not come from a browser's own
  // transport may carry none, and that is "no wait named", not a fault of its own.
  const written = response.headers?.get('Retry-After')?.trim();
  if (!written) {
    return undefined;
  }
  if (/^\d+$/.test(written)) {
    return Math.min(Number(written) * 1000, RETRY_AFTER_CEILING_MS);
  }
  // Only the one date spelling HTTP writes today. The engine's own date reading is far more
  // generous than that — it makes a year out of "-5" and a day out of "1.5" — and a wait
  // conjured from a value nobody meant as a date is worse than no wait.
  if (!HTTP_DATE.test(written)) {
    return undefined;
  }
  const at = Date.parse(written);
  if (Number.isNaN(at)) {
    return undefined;
  }
  return Math.min(Math.max(at - now, 0), RETRY_AFTER_CEILING_MS);
}

/**
 * How long to wait before attempt number `failureCount` of a read that failed.
 *
 * <b>The server's number where it gave one, and otherwise the wait this client always used.</b>
 * A read refused for being asked too often is retried — rate limiting clears by itself — and
 * retried a second, two and four later it spends three more requests of the allowance it was just
 * told is used up, which is how a page that was merely busy becomes a page that stays refused. So
 * a refusal that says when to come back is taken at its word. Everything else doubles from one
 * second, capped at thirty: the query library's own pacing, written out because supplying this
 * function replaces it.
 */
export function retryDelay(failureCount: number, error: unknown): number {
  if (error instanceof ApiError && error.retryAfterMs !== undefined) {
    return error.retryAfterMs;
  }
  return Math.min(1000 * 2 ** failureCount, 30_000);
}

/**
 * Typed API client generated from the server OpenAPI contract.
 * `schema.d.ts` is generated — regenerate with `npm run generate:api`, never hand-edit.
 */
/**
 * Sends `request`, and when the server refuses its bearer, renews the sign-in once and asks again.
 *
 * <b>Why the transport does this rather than each screen.</b> The sign-in is held in memory and its
 * token lasts minutes. It is renewed once, shortly before it runs out, and a renewal that finds no
 * connection is never tried again — so a laptop that slept, or a phone that lost its signal, across
 * that moment wakes holding a token the server refuses. Without this every read and every save from
 * then on is refused as coming from nobody, and only a reload, which throws away an open form, gets
 * out of it. This is the one place every request passes through, so it is the one place to mend it.
 *
 * <ul>
 * <li>Renewed: the request is sent again, once, with the new bearer. Its body is held from the
 * first send, because a request's body can be read only once; it carries every header the first
 * send had, the version a save opened with among them.</li>
 * <li>Lapsed — nothing to renew with, or the server said no: the refusal goes to the caller, and
 * the shell is told the sign-in has ended, so that it can offer signing in again. It is not begun
 * from here: it is a full redirect, and the request may be a refetch nobody asked for or a save
 * whose form holds the only copy of what was typed. The person leaves when they choose to.</li>
 * <li>No answer: the refusal goes to the caller; nothing more can be done until the network is
 * back.</li>
 * </ul>
 *
 * A request that carried no bearer is left alone: a visitor without an account opening a link that
 * needs one is not a sign-in that ran out, and the page that made it says so and offers signing in.
 */
export async function renewsALapsedSignIn(request: Request): Promise<Response> {
  const response = await sendRenewing(request);
  // Before the caller has the answer, so that the message it shows for a failure finds it noted.
  await noteFailedResponse(response);
  return response;
}

async function sendRenewing(request: Request): Promise<Response> {
  if (!request.headers.has('Authorization')) {
    return fetch(request);
  }

  // The body is read into memory once and each send gets a request of its own around it. Not
  // `request.clone()`: a clone splits the body into a stream, and a request sent with a streamed
  // body carries no body the browser's own tools can show — the network panel, and every check
  // that reads what a write sent, would see an empty one.
  const body = request.body ? await request.arrayBuffer() : undefined;
  const send = (authorization?: string) => {
    const copy = new Request(request, body === undefined ? {} : { body });
    if (authorization) {
      copy.headers.set('Authorization', authorization);
    }
    return fetch(copy);
  };

  return renewingALapsedSignInOnce(send);
}

/**
 * The rule {@link renewsALapsedSignIn} applies, for any way of sending a request.
 *
 * `send` sends the request once — with the bearer it was built with when called with nothing, or
 * with the one given — and answers with something that has the answer's status. A refusal as coming
 * from nobody (401) is renewed past once through the single-flight renewal and sent again with the
 * new bearer; a sign-in that cannot be renewed is announced to the shell; either way the caller gets
 * the last answer. Exported for the one request that cannot go through `fetch` at all — an upload
 * that reports its progress — so that it obeys this rule rather than a copy of it. Call it only for
 * a request that carried a bearer: one that carried none is a visitor, not a lapsed sign-in.
 */
export async function renewingALapsedSignInOnce<T extends { status: number }>(
  send: (authorization?: string) => Promise<T>,
): Promise<T> {
  const answer = await send();
  if (answer.status !== 401) {
    return answer;
  }

  const renewal = await renewSignIn();
  if (renewal === 'renewed') {
    const user = await userManager.getUser();
    return send(user?.access_token ? `Bearer ${user.access_token}` : undefined);
  }

  if (renewal === 'lapsed') {
    signInLapsed();
  }
  return answer;
}

export const api = createClient<paths>({ baseUrl: '/', fetch: renewsALapsedSignIn });

// The signed-in account, on every request. Named and exported rather than written inline, because
// one other caller has to make a request the same way this client does — see the read below.
export const carriesTheAccountsBearer = {
  async onRequest({ request }: { request: Request }) {
    const user = await userManager.getUser();
    if (user?.access_token) {
      request.headers.set('Authorization', `Bearer ${user.access_token}`);
    }
    return request;
  },
};

api.use(carriesTheAccountsBearer);

// The language the person is reading the site in, on every request.
//
// Some answers are written by the server rather than by this client — the lines in the inbox are,
// so that an operator who rewrites a message is read in the new wording without a client release.
// The server picks the language from this header first and only then from the language the
// account last saved, which is the right order: somebody who switches the site to Romanian on a
// browser installed in English wants Romanian now, not at their next sign-in. Without the header
// they would get their browser's language instead, and a page half in each.
export const sendsTheReadingLanguage = {
  onRequest({ request }: { request: Request }) {
    const language = i18n.resolvedLanguage ?? i18n.language;
    if (language) {
      request.headers.set('Accept-Language', language);
    }
    return request;
  },
};

api.use(sendsTheReadingLanguage);

// Which of the person's tabs a request came from, so the activity log can tell two tabs of one
// sitting apart. A small number kept for the tab's life, never anything about the person.
export const namesTheTab = {
  onRequest({ request }: { request: Request }) {
    const tab = tabId();
    if (tab) {
      request.headers.set('X-SilexGis-Tab', tab);
    }
    return request;
  },
};

api.use(namesTheTab);

// Optimistic-concurrency threading: remember the version each answer carries and replay it as
// If-Match on the matching PUT/DELETE, so protected edits are checked against the version the
// user actually holds. Keyed by resource path. Nothing is sent when no version was captured
// (last-write-wins).
const etags = new Map<string, string>();

// The version of a run of rows a resource stands at the head of — a repeating event's occurrence
// and every later one — which the server answers with beside the ordinary tag. A write that
// reaches the whole run sends this one: the ordinary tag speaks for one row only.
const runVersions = new Map<string, string>();

// When each read still on its way was sent, and when a write last filed a version for each
// resource, on one counter. A read sent before a write and answered after it speaks for the record
// as it stood before the write: its tag is older than the one the write filed, though it arrives
// later, and filing it would make the next save carry a version the server has moved past — to be
// refused as somebody else's change when nobody else made one. Such a read files nothing.
let versionClock = 0;
const readsSentAt = new Map<string, number>();
const writtenAt = new Map<string, number>();

function resourcePath(url: string): string {
  try {
    return new URL(url, window.location.origin).pathname;
  } catch {
    return url;
  }
}

/**
 * Which resource an answer's entity tag belongs to, or nothing when the answer does not say.
 *
 * A read or a full update answers with the resource itself, so the tag is the request path's. A
 * creation answers with the new resource, which Location names. An action posted beside a
 * resource — a trip's state move, say — answers with the version of the resource it moved and
 * names it in Content-Location; without that header the tag is nobody's and is not kept, because
 * filing it under the action's own path would guard nothing and filing it under a guessed path
 * could guard the wrong thing.
 */
function versionedResource(request: Request, response: Response): string | undefined {
  const named = response.headers.get('Content-Location');
  if (named) {
    return resourcePath(named);
  }
  if (response.status === 201) {
    const created = response.headers.get('Location');
    return created ? resourcePath(created) : undefined;
  }
  if (request.method === 'GET' || request.method === 'PUT') {
    return resourcePath(request.url);
  }
  return undefined;
}

/**
 * Files the version each answer carries under the resource it is of, and replays it on the next
 * full update or delete of that resource. A write's answer counts exactly as a read's does: the
 * version a write produced is what the next write must carry, and a client that learned versions
 * only from reads was one behind after every save, so a second save a moment later was refused as
 * a conflict nobody could see.
 *
 * <b>A version the caller named itself is left alone.</b> The newest version filed is the right
 * one for a write made from what is on screen now. It is the wrong one for a form that was filled
 * in from an earlier read: the page under an open form goes on re-reading the record, each read
 * files a newer version, and replaying that over the form's save would present somebody else's
 * change as already seen and write the form's older values over it. Such a caller sends the
 * version it started from, and this must not replace it.
 */
export const threadsVersions = {
  onRequest({ request, id }: { request: Request; id?: string }) {
    if (request.method === 'GET' && id) {
      readsSentAt.set(id, ++versionClock);
    }
    if (
      (request.method === 'PUT' || request.method === 'DELETE') &&
      !request.headers.has('If-Match')
    ) {
      const etag = etags.get(resourcePath(request.url));
      if (etag) {
        request.headers.set('If-Match', etag);
      }
    }
    return request;
  },
  onResponse({ request, response, id }: { request: Request; response: Response; id?: string }) {
    const sentAt = id === undefined ? undefined : readsSentAt.get(id);
    if (id !== undefined) {
      readsSentAt.delete(id);
    }
    const etag = response.headers.get('ETag');
    const runVersion = response.headers.get('X-Series-Version');
    if (etag || runVersion) {
      const resource = versionedResource(request, response);
      if (request.method !== 'GET' && resource) {
        writtenAt.set(resource, ++versionClock);
      }
      const overtaken =
        request.method === 'GET' &&
        resource !== undefined &&
        sentAt !== undefined &&
        (writtenAt.get(resource) ?? 0) > sentAt;
      if (resource && !overtaken) {
        if (etag) {
          etags.set(resource, etag);
        }
        if (runVersion) {
          runVersions.set(resource, runVersion);
        } else if (request.method === 'GET') {
          // A read that no longer answers with one (the event left its series) must not leave the
          // last one standing to be replayed.
          runVersions.delete(resource);
        }
      }
    }
    return response;
  },
  onError({ id }: { id?: string }) {
    if (id !== undefined) {
      readsSentAt.delete(id);
    }
  },
};

api.use(threadsVersions);

const whenAnswered = new Set<() => void>();

/**
 * Tells `listener` each time the server answers one of this client's requests with a yes.
 *
 * <b>For something that is waiting for the server to be there again.</b> What the browser says
 * about its connection is not that: it goes on calling itself online through a signal too weak to
 * carry a request, through a network with no way out of it, and through a server that is
 * restarting. A request that was just answered is the one thing that does show the server can be
 * reached — so whatever is waiting is told here, rather than asking on a clock of its own.
 *
 * Only a yes counts. A refusal is an answer too, but the commonest one after an outage is that the
 * sign-in ran out, and whatever is waiting would meet the same refusal.
 */
export function onServerAnswered(listener: () => void): () => void {
  whenAnswered.add(listener);
  return () => {
    whenAnswered.delete(listener);
  };
}

export const tellsWhenTheServerAnswered = {
  onResponse({ response }: { response: Response }) {
    if (response.ok) {
      for (const listener of whenAnswered) {
        try {
          listener();
        } catch {
          // Somebody waiting on the server must never be the reason an answer is lost to the
          // caller it was for.
        }
      }
    }
    return response;
  },
};

api.use(tellsWhenTheServerAnswered);

/**
 * The version last read for a resource, for a write the replay above cannot thread by itself.
 *
 * An action posted to a sub-path of a resource — announcing a trip, say — is a write on that
 * resource and the server checks the precondition exactly as it does on a full update, but the
 * request's own path is not the one the ETag was captured under and its method is not one that
 * carries a precondition by default. Callers in that position ask for the version here and set
 * the header themselves, so the opt-in stays visible at the call site: replaying preconditions
 * onto every POST would start refusing action endpoints that never asked for one.
 */
export function lastReadETag(path: string): string | undefined {
  return etags.get(path);
}

/**
 * The version of the run last read for a resource — a repeating event's occurrence and every later
 * one — for a write that changes all of them. Absent when the resource is part of no run.
 */
export function lastReadRunVersion(path: string): string | undefined {
  return runVersions.get(path);
}

// What the application asked the server, kept as part of the trail attached to an error report.
// Development only, and only what a request line would say — method, path, status. It is here rather
// than around each call because this is the one place every request already passes through, and the
// answer a request got is very often what explains the error that follows it.
if (import.meta.env.DEV) {
  api.use({
    onResponse({ request, response }) {
      recordBreadcrumb('api', `${request.method} ${new URL(request.url).pathname} → ${response.status}`);
      return response;
    },
  });
}

/**
 * Sends a request the typed client cannot make — a file to save, an export with a body of its own, a
 * coordinate system read by a map library — the way the typed client sends its own.
 *
 * Three steps of that client have to be repeated, and each is a defect if skipped: the account's
 * bearer, or the request is refused; the language the person reads in, or words the server writes
 * into the answer come back in another; and the renewal of a sign-in that ran out while the tab was
 * open, or such a request alone is refused as coming from nobody after a laptop slept, while every
 * screen around it recovers. `input` is resolved against this page's address.
 */
export async function sendAsTheAccount(input: Request | string, init?: RequestInit): Promise<Response> {
  const request =
    input instanceof Request ? input : new Request(new URL(input, window.location.origin), init);
  await carriesTheAccountsBearer.onRequest({ request });
  sendsTheReadingLanguage.onRequest({ request });
  return renewsALapsedSignIn(request);
}

/**
 * One GET, made the way the generated client makes one, for a route the contract document does not
 * describe yet.
 *
 * <p>
 * The typed client is built from the contract the server publishes, so a route added in the same
 * change as the screen reading it cannot be reached through that client until the document has been
 * generated again. This is the way through meanwhile — and it goes through the same steps rather
 * than around them, which is the whole reason it lives here beside them rather than beside its
 * callers.
 * </p>
 * <p>
 * Three of those steps matter and each is a defect if it is skipped. The account's bearer, or the
 * request is refused. The language the person is reading in, or a sentence the server wrote comes
 * back in a language they did not choose — and these routes have such sentences, because what a
 * neighbouring library said is the server's to word. And the trail of requests kept in development,
 * without which an error report is silent about exactly the newest and least-proven surface.
 * </p>
 * <p>
 * Refusals arrive as the same error carrying the server's own stable code, so a screen goes on
 * choosing its wording from the code rather than from a sentence written for a person.
 * </p>
 */
export async function readJson<T>(path: string): Promise<T> {
  const request = new Request(new URL(path, window.location.origin), {
    headers: { Accept: 'application/json' },
  });
  const response = await sendAsTheAccount(request);

  if (import.meta.env.DEV) {
    recordBreadcrumb(
      'api',
      `${request.method} ${new URL(request.url).pathname} → ${response.status}`,
    );
  }

  if (!response.ok) {
    const problem = (await response.json().catch(() => undefined)) as
      | Record<string, unknown>
      | undefined;

    throw new ApiError(
      response.status,
      typeof problem?.code === 'string' ? problem.code : undefined,
      typeof problem?.detail === 'string' ? problem.detail : undefined,
      problem,
      retryAfterOf(response),
    );
  }

  return (await response.json()) as T;
}
