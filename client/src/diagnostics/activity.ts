// SPDX-License-Identifier: AGPL-3.0-or-later
//
// What this browser tells the installation's activity log: which page it opened, and which of the
// person's tabs a request came from.
//
// A page is reported by its shape, never by its address. Every segment that is not a plain route
// word — an id, a number, a share link's token, a short code — is replaced, so what reaches the
// log is "/caves/:id" and the cave's id beside it, and no link that opens anything is ever
// written down. Reports go only from a signed-in browser (the server keeps visitors' pages
// itself, from the requests they make), and only while the installation keeps pages at all: told
// it does not, the browser stops asking for a while instead of asking on every click.
import { userManager } from '../auth/auth.tsx';

const ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const ROUTE_WORD = /^[a-z][a-z-]*$/;
const PAGE_URL = '/api/v1/activity/pages';
const TAB_KEY = 'silexgis.activityTab';

/** How long a browser told that pages are not kept waits before asking again. */
export const QUIET_AFTER_NO = 10 * 60 * 1000;

export interface PageShape {
  page: string;
  targetType?: string;
  targetId?: string;
}

/** The shape of a page's address, and the record it shows when its address names one. */
export function pageShapeOf(pathname: string): PageShape {
  const segments = pathname.split('/').filter((s) => s.length > 0);
  const shape: PageShape = { page: '/' };
  const words = segments.map((segment, i) => {
    if (ID.test(segment)) {
      if (shape.targetId === undefined) {
        shape.targetId = segment.toLowerCase();
        const before = segments[i - 1];
        if (before !== undefined && ROUTE_WORD.test(before)) {
          shape.targetType = before;
        }
      }
      return ':id';
    }
    if (/^\d+$/.test(segment)) {
      return ':id';
    }
    return ROUTE_WORD.test(segment) ? segment : ':key';
  });
  shape.page = `/${words.join('/')}`.slice(0, 120);
  return shape;
}

/**
 * This tab's number, kept for as long as the tab is: two tabs of one sitting are told apart by it.
 * A small number rather than an id, because all it has to do is differ from the person's other tabs.
 */
export function tabId(): string {
  try {
    let tab = sessionStorage.getItem(TAB_KEY);
    if (!tab) {
      tab = String(1 + Math.floor(Math.random() * 30_000));
      sessionStorage.setItem(TAB_KEY, tab);
    }
    return tab;
  } catch {
    // Storage refused (a locked-down browser): every request is then simply of no named tab.
    return '';
  }
}

let lastPage: string | undefined;
let quietUntil = 0;

/** Tells the log a page was opened, unless it is the page already reported or pages are not kept. */
export async function reportPageOpened(pathname: string, now: number = Date.now()): Promise<void> {
  if (pathname === lastPage || now < quietUntil) {
    return;
  }
  lastPage = pathname;
  try {
    const user = await userManager.getUser();
    if (!user?.access_token) {
      return;
    }
    const tab = tabId();
    const response = await fetch(PAGE_URL, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${user.access_token}`,
        ...(tab ? { 'X-SilexGis-Tab': tab } : {}),
      },
      body: JSON.stringify(pageShapeOf(pathname)),
      keepalive: true,
    });
    if (response.ok) {
      const answer = (await response.json()) as { keep?: boolean };
      if (answer.keep === false) {
        quietUntil = now + QUIET_AFTER_NO;
      }
    }
  } catch {
    // A report that does not land costs one row of a log, which is not worth telling anybody about.
  }
}

/** Forgets what was reported, for tests. */
export function resetPageReports(): void {
  lastPage = undefined;
  quietUntil = 0;
}
