// SPDX-License-Identifier: AGPL-3.0-or-later
import { spawnSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { expect, type Page } from '@playwright/test';
import { asPerson } from './arrange.ts';
import { bearerToken } from './rastermapApi.ts';

/**
 * Why a git-server spec skips, or null when it may run. The specs need a git server the application
 * administers, which the ordinary browser run does not start: `scripts/e2e-git-server.mjs` starts
 * one, of the deployment's own image, and runs them against it.
 */
export const noGitServerBecause: string | null =
  process.env.SILEXGIS_E2E_GIT_SERVER && process.env.SILEXGIS_E2E_GIT_URL
    ? null
    : 'runs through scripts/e2e-git-server.mjs, which starts a git server of its own';

/** The git server's address, as the browser and git on this machine reach it. */
export const gitUrl = (process.env.SILEXGIS_E2E_GIT_URL ?? '').replace(/\/$/, '');

/** A git account and a token of it, made for a flow through the person's own routes. */
export interface GitCredential {
  username: string;
  secret: string;
}

/** Makes `page`'s person a git account and a token of `access`, the way the settings page does. */
export async function gitCredential(page: Page, username: string, access: 'read' | 'write'): Promise<GitCredential> {
  await asPerson(page, 'POST', '/api/v1/me/git-account', { username });
  const offered = await asPerson<{ defaultDays: number }>(page, 'GET', '/api/v1/me/git-tokens');
  const made = await asPerson<{ secret: string }>(page, 'POST', '/api/v1/me/git-tokens', {
    name: `e2e ${access}`,
    access,
    expiresInDays: offered.defaultDays,
  });
  return { username, secret: made.secret };
}

/** Asks the application to bring the git server in line with its rules now, as an administrator. */
export async function syncGitServer(adminPage: Page): Promise<void> {
  const response = await adminPage.request.post('/api/v1/admin/git-server/sync', {
    headers: { Authorization: `Bearer ${await bearerToken(adminPage)}` },
  });
  expect(response.status(), 'the git server sync answered').toBe(202);
}

/** The outcome of one git command: its exit status and what it printed, with no secret in either. */
export interface GitOutcome {
  status: number;
  output: string;
}

/**
 * Runs git with `credential` given as a header, never in an address or an argument a process list
 * shows: the header is passed through the environment, which only this process and git read.
 */
export function git(cwd: string, args: string[], credential?: GitCredential): GitOutcome {
  const env: Record<string, string> = {
    ...(process.env as Record<string, string>),
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_TERMINAL_PROMPT: '0',
  };
  if (credential) {
    const basic = Buffer.from(`${credential.username}:${credential.secret}`).toString('base64');
    env.GIT_CONFIG_COUNT = '1';
    env.GIT_CONFIG_KEY_0 = 'http.extraHeader';
    env.GIT_CONFIG_VALUE_0 = `Authorization: Basic ${basic}`;
  }
  const result = spawnSync(
    'git',
    ['-c', 'user.name=Test Author', '-c', 'user.email=author@t.local', '-c', 'commit.gpgsign=false', ...args],
    { cwd, env, encoding: 'utf8' },
  );
  const output = `${result.stdout ?? ''}${result.stderr ?? ''}`;
  return { status: result.status ?? 1, output: credential ? output.replaceAll(credential.secret, '<token>') : output };
}

/** An invented Therion project in a fresh local repository on `main`, ready to push. */
export function inventedProject(directory: string): void {
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, 'thconfig'), 'encoding utf-8\nsource cave.th\nexport map -o cave.pdf\n');
  writeFileSync(
    path.join(directory, 'cave.th'),
    'encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n    1 2 10.0 0 0\n  endcentreline\nendsurvey\n',
  );
  for (const args of [['init', '--quiet', '--initial-branch', 'main'], ['add', '--all'], ['commit', '--quiet', '-m', 'invented survey']]) {
    const outcome = git(directory, args);
    expect(outcome.status, outcome.output).toBe(0);
  }
}

/**
 * Repeats `attempt` until it holds. The application brings the git server in line with a change of
 * rules in a job of its own, so what a change grants or takes away reaches the server a moment later.
 */
export async function eventually(label: string, attempt: () => boolean | Promise<boolean>, timeoutMs = 60_000): Promise<void> {
  await expect.poll(attempt, { message: label, timeout: timeoutMs, intervals: [1000, 2000, 3000] }).toBe(true);
}
