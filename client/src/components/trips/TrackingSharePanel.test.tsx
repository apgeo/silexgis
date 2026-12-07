// SPDX-License-Identifier: AGPL-3.0-or-later
import { App } from 'antd';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { fireEvent } from '@testing-library/dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import '../../i18n';
import type { TripTrackingShare } from '../../api/hooks.ts';

const SHARE = '11111111-1111-1111-1111-111111111111';
const TOKEN = 'abcDEF-123_xyz';

const mint = vi.fn();
const revoke = vi.fn();
const replace = vi.fn();
let shares: { data?: TripTrackingShare[]; error: unknown } = {
  data: [],
  error: null,
};

vi.mock('../../api/hooks.ts', () => ({
  useTripTrackingShares: () => shares,
  useMintTripTrackingShare: () => ({ mutateAsync: mint, isPending: false }),
  useRevokeTripTrackingShare: () => ({ mutateAsync: revoke, isPending: false }),
  useReplaceTripTrackingShare: () => ({
    mutateAsync: replace,
    isPending: false,
  }),
}));

vi.mock('../../hooks/useCoarsePointer.ts', () => ({
  useCoarsePointer: () => false,
}));

const { default: TrackingSharePanel } = await import('./TrackingSharePanel.tsx');

/** Presses "make the link" and answers the question it asks before anything is made. */
async function mintThroughConfirmation() {
  fireEvent.click(screen.getByTestId('trip-tracking-publish-mint'));
  fireEvent.click(await screen.findByTestId('trip-tracking-publish-mint-confirm'));
}

function view(canEdit = true, publishesRealNames = true, published = true) {
  return render(
    <App>
      <TrackingSharePanel
        tripLogId="trip-1"
        tripTitle="Peștera Demo Mare"
        canEdit={canEdit}
        publishesRealNames={publishesRealNames}
        published={published}
      />
    </App>,
  );
}

beforeEach(() => {
  // The fixtures below are dated September 2026 and the panel reads them against today's clock,
  // so today is pinned beside them. Left to the real clock, every "live" link lapses on its own
  // expiry date and three assertions turn red that morning with nothing in the code changed —
  // which is what happened on 2026-10-01. Only Date is faked: timers stay real so waitFor works.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2026-09-14T12:00:00Z'));
  shares = { data: [], error: null };
  mint.mockReset();
  revoke.mockReset();
  replace.mockReset();
  mint.mockResolvedValue({
    id: SHARE,
    token: TOKEN,
    createdAt: '2026-09-14T10:00:00Z',
    expiresAt: '2026-10-01T10:00:00Z',
  });
  revoke.mockResolvedValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  cleanup();
});

describe('publishing a tracked trip', () => {
  it('names the card for what it makes and who can open it, not as publishing the trip', () => {
    view();
    const card = screen.getByTestId('trip-tracking-publish');
    expect(card).not.toHaveTextContent(/Publish this trip/);
    expect(card).toHaveTextContent(/Public follow link/);
    expect(card).toHaveTextContent(/anyone with the address/i);
    expect(card).toHaveTextContent(/no account/i);
  });

  /**
   * One press used to put a page on the internet with the party's names and last places on it,
   * while the members-only Publish at the top of the same page asks first. The one that reaches
   * people with no account asks too, and says to whom, what and until when before anything exists.
   */
  it('asks once before making the link, saying who can open it, what it shows and until when', async () => {
    view();

    fireEvent.click(screen.getByTestId('trip-tracking-publish-mint'));
    const question = await screen.findByTestId('trip-tracking-publish-mint-question');
    expect(mint).not.toHaveBeenCalled();
    expect(question).toHaveTextContent(/Anyone with the address/);
    expect(question).toHaveTextContent(/without an account/);
    expect(question).toHaveTextContent(/real names/);
    expect(question).toHaveTextContent(/last reported/);
    expect(question).toHaveTextContent(/until the watch is closed/);
    expect(question).toHaveTextContent(/unless somebody has been given a name of their own/);

    fireEvent.click(await screen.findByTestId('trip-tracking-publish-mint-confirm'));
    await waitFor(() => expect(mint).toHaveBeenCalledTimes(1));
  });

  it('says in the question that names are not shown where the installation hides them', async () => {
    view(true, false);

    fireEvent.click(screen.getByTestId('trip-tracking-publish-mint'));
    const question = await screen.findByTestId('trip-tracking-publish-mint-question');
    expect(question).toHaveTextContent(/Caver 1/);
    expect(question).not.toHaveTextContent(/real names/);
    // A participant given a public name for this trip is shown under it whatever the setting.
    expect(question).toHaveTextContent(/unless somebody has been given a name of their own/);
  });

  it('gives the end of a minted link as a day and a time of day, without seconds', async () => {
    view();
    await mintThroughConfirmation();
    const expires = await screen.findByTestId('trip-tracking-publish-minted-expires');
    // The mint answered 10:00:00Z; the sentence names the minute, never a ":00" of seconds.
    expect(expires.textContent).toMatch(/\d{1,2}:\d{2}(?!:\d)/);
    expect(expires.textContent).not.toMatch(/\d{1,2}:\d{2}:\d{2}/);
  });

  it('is offered to nobody who cannot write the trip', () => {
    view(false);

    expect(screen.queryByTestId('trip-tracking-publish')).toBeNull();
    expect(screen.queryByTestId('trip-tracking-publish-mint')).toBeNull();
  });

  it('says plainly that an unpublished trip cannot be followed', () => {
    view();

    expect(screen.getByText(/This trip is not published/)).toBeInTheDocument();
  });

  /**
   * That a publication ends by itself, said before the button is pressed.
   *
   * <b>The failure it answers is the one revoking cannot.</b> The block this panel hands out puts
   * the token into a club's own article, which is indexed and archived — so an address handed over
   * in March goes on being fetchable from a page nobody has edited since, and taking the link back
   * relies on somebody remembering that the article exists. The page ends on its own now, and the
   * person about to paste it is the one who has to know that.
   */
  it('says a link ends on its own, and says so before there is one', () => {
    view();

    // True with a grace period and without one. An installation keeps none unless it sets one,
    // so the following ends when the watch is closed; where one is kept, the page goes on
    // answering, saying the trip is over, until it has run out — which is what the confirmation
    // of closing a watch says too. And neither is the link stopping "working": the sentence is
    // about following, and goes on to say what the address still opens.
    const ends = screen.getByTestId('trip-tracking-publish-ends');
    expect(ends).toHaveTextContent(
      /stops following on its own: when the watch is closed — or, where this installation keeps a grace period after closing, when that has run out/,
    );
    expect(ends).not.toHaveTextContent(/stops working/);
    expect(ends).toHaveTextContent(/in any case on the date below/);
    // And true of what comes after: the address is not dead then. Past trips are on unless an
    // installation switches them off, and a link that has run out still opens its trip among
    // them, party and all, until somebody takes it back. The sentence used to promise the
    // opposite — that an address left in an article "does not go on showing the party for
    // ever" — to the one person deciding whether to paste it into an article.
    expect(ends).toHaveTextContent(
      /unless past trips are switched off for this installation, the same address goes on opening this trip among its cave’s past trips — the party with it — until the link is taken back/,
    );
    expect(ends).not.toHaveTextContent(/stops working|for ever/);
    // Never folded behind "More": the general explanation above it may be, but this is the
    // sentence about what readers without an account go on seeing, beside the button that
    // publishes. A folded paragraph would show only its first clause.
    expect(ends.querySelector('[data-folded]')).toBeNull();
    expect(within(ends).queryByRole('button')).toBeNull();
  });

  /**
   * That the party is told, said to the person who is about to publish.
   *
   * The other half of the naming disclosure: an installation publishes real names by default, and
   * the people named are the rest of the club. They are now told at the moment a link is minted,
   * and whoever mints it should know that before pressing rather than be surprised by a reply.
   */
  it('says everybody on the trip is told, beside the sentence about names', () => {
    view();

    expect(screen.getByTestId('trip-tracking-publish-tells-party')).toHaveTextContent(
      /Everybody on this trip who has an account is told/,
    );
  });

  /**
   * When the address stops working, said at the one moment the address exists.
   *
   * The token is shown exactly once, so this is the only screen on which somebody can write
   * "this link works until …" beside the thing they are pasting into a website.
   */
  it('says when the minted address stops working, beside the address', async () => {
    view();

    await mintThroughConfirmation();

    await waitFor(() =>
      expect(screen.getByTestId('trip-tracking-publish-minted-expires')).toHaveTextContent(
        /stops following the party on/,
      ),
    );
    // Following is what ends on that date. The address itself goes on opening the trip among
    // the past trips, and "stops working" beside the address said it would not.
    expect(screen.getByTestId('trip-tracking-publish-minted-expires')).toHaveTextContent(
      /it then still opens this trip among its cave’s past trips until you take it back/,
    );
    // The positive twin of the date being there at all: it is the server's answer rather than a
    // constant, so it has to be the date this mint came back with.
    expect(screen.getByTestId('trip-tracking-publish-minted-expires')).toHaveTextContent(/2026/);
  });

  /**
   * A link that has run out is listed as run out, with both of its buttons, and one that has not
   * is listed as working.
   *
   * <b>Running out ends the following, not the publication.</b> A link nobody took back is what
   * keeps a finished trip among its cave's past trips, and every finished trip's link is in this
   * state a fortnight after the trip. This panel used to drop such a row and say the trip was not
   * published, while its address went on opening the cave's history — and there was then nothing
   * to press Replace or Take it back on.
   *
   * The two rows differ in one field, so what is being read is the expiry and not the presence of
   * a row; and the run-out half is seen under both answers about the trip, because nothing about
   * the trip changes what a run-out link is.
   */
  it('lists a link that has run out as run out, still replaceable and still revocable', async () => {
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          // Well past: this test must not start failing on a particular Tuesday.
          expiresAt: '2020-01-01T00:00:00Z',
        },
      ],
      error: null,
    };
    for (const published of [false, true]) {
      const lapsed = view(true, true, published);
      expect(screen.getByTestId(`trip-tracking-publish-share-${SHARE}`)).toBeInTheDocument();
      expect(screen.queryByText(/This trip is not published/)).toBeNull();
      const status = screen.getByTestId(`trip-tracking-publish-status-${SHARE}`);
      expect(status).toHaveTextContent('Run out');
      expect(status).not.toHaveTextContent('Live');
      const expires = screen.getByTestId(`trip-tracking-publish-expires-${SHARE}`);
      expect(expires).toHaveTextContent(/Ran out/);
      expect(expires).toHaveTextContent(/still keep this trip among its cave’s past trips/);
      expect(expires).not.toHaveTextContent(/Works until/);
      expect(expires).not.toHaveTextContent(/works again/);
      expect(screen.getByTestId(`trip-tracking-publish-replace-${SHARE}`)).toBeInTheDocument();
      expect(screen.getByTestId(`trip-tracking-publish-revoke-${SHARE}`)).toBeInTheDocument();
      lapsed.unmount();
    }

    // Replacing it goes to the server like any other replacement, and the fresh address is shown.
    replace.mockResolvedValue({
      id: '22222222-2222-2222-2222-222222222222',
      token: TOKEN,
      createdAt: '2026-09-14T11:00:00Z',
      expiresAt: '2020-01-01T00:00:00Z',
    });
    const replacing = view(true, true, false);
    fireEvent.click(screen.getByTestId(`trip-tracking-publish-replace-${SHARE}`));
    fireEvent.click(
      within(await screen.findByRole('tooltip')).getByRole('button', {
        name: 'Replace link',
      }),
    );
    await waitFor(() =>
      expect(replace).toHaveBeenCalledWith({
        tripLogId: 'trip-1',
        shareId: SHARE,
      }),
    );
    expect(await screen.findByTestId('trip-tracking-publish-link')).toHaveValue(
      `${window.location.origin}/shared/trips/${TOKEN}`,
    );

    // Taking it back says what that costs: the trip leaves the cave's past trips.
    fireEvent.click(screen.getByTestId(`trip-tracking-publish-revoke-${SHARE}`));
    expect(
      await screen.findByText(/removes this trip from its cave’s past trips/),
    ).toBeInTheDocument();
    replacing.unmount();

    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          expiresAt: '2099-01-01T00:00:00Z',
        },
      ],
      error: null,
    };
    view();
    expect(screen.getByTestId(`trip-tracking-publish-share-${SHARE}`)).toBeInTheDocument();
    expect(screen.getByTestId(`trip-tracking-publish-expires-${SHARE}`)).toHaveTextContent(
      /Works until/,
    );
  });

  /**
   * What the page will show is said before anybody presses the button, and again beside the
   * address once there is one.
   *
   * The people named are not the person pressing the button — they are the rest of the club — so a
   * link that puts their names in front of the internet must not be minted by somebody who was
   * never told it would. Both sentences are asserted together with the other setting's, because a
   * notice that is always on screen says nothing: only the pair proves this one is reading the
   * installation's answer rather than reciting a constant.
   */
  it('says the page will name people, before the link exists and beside it', async () => {
    view(true, true);

    expect(screen.getByTestId('trip-tracking-publish-names')).toHaveTextContent(
      /publishes real names/,
    );
    await mintThroughConfirmation();

    await waitFor(() =>
      expect(screen.getByTestId('trip-tracking-publish-minted-names')).toHaveTextContent(
        /real names/,
      ),
    );
  });

  it('says the opposite where the installation has turned names off', async () => {
    view(true, false);

    expect(screen.getByTestId('trip-tracking-publish-names')).toHaveTextContent(
      /Names are not published here/,
    );
    expect(screen.getByTestId('trip-tracking-publish-names')).toHaveTextContent(/Caver 1/);
    await mintThroughConfirmation();

    await waitFor(() =>
      expect(screen.getByTestId('trip-tracking-publish-minted-names')).toHaveTextContent(
        /not people's names/,
      ),
    );
  });

  it('shows the address and the website block together, once, when a link is minted', async () => {
    // Forced rather than chosen: the token exists in exactly one response and is stored only as a
    // hash, so there is no later moment at which either could be produced.
    view();
    await mintThroughConfirmation();

    await waitFor(() => expect(screen.getByTestId('trip-tracking-publish-minted')).toBeVisible());
    expect(screen.getByText(/only time it is shown/)).toBeInTheDocument();

    const link = screen.getByTestId('trip-tracking-publish-link') as HTMLInputElement;
    expect(link.value).toBe(`${window.location.origin}/shared/trips/${TOKEN}`);

    const embed = screen.getByTestId('trip-tracking-publish-snippet') as HTMLTextAreaElement;
    expect(embed.value).toContain(`/shared/trips/${TOKEN}/embed`);
    expect(embed.value).toContain('aspect-ratio:');
  });

  it('names a language in the address and the block only when one is picked, and mints nothing for it', async () => {
    view();
    await mintThroughConfirmation();
    await waitFor(() => expect(screen.getByTestId('trip-tracking-publish-minted')).toBeVisible());

    const link = () => (screen.getByTestId('trip-tracking-publish-link') as HTMLInputElement).value;
    const block = () =>
      (screen.getByTestId('trip-tracking-publish-snippet') as HTMLTextAreaElement).value;
    // Untouched, both say nothing about language: the page opens as the installation does.
    expect(link()).not.toContain('lang=');
    expect(block()).not.toContain('lang=');

    const choices = screen.getByTestId('trip-tracking-publish-language');
    fireEvent.click(within(choices).getByText('English'));

    expect(link()).toBe(`${window.location.origin}/shared/trips/${TOKEN}?lang=en`);
    expect(block()).toContain(`/shared/trips/${TOKEN}/embed?lang=en"`);

    fireEvent.click(within(choices).getByText('Română'));
    expect(link()).toBe(`${window.location.origin}/shared/trips/${TOKEN}?lang=ro`);

    fireEvent.click(within(choices).getByText('None named'));
    expect(link()).toBe(`${window.location.origin}/shared/trips/${TOKEN}`);
    // One link throughout: the language is in the address, not in what was created.
    expect(mint).toHaveBeenCalledTimes(1);
  });

  it('captions the frame with the trip, since it will sit on somebody else’s page', async () => {
    view();
    await mintThroughConfirmation();

    return waitFor(() => {
      const embed = screen.getByTestId('trip-tracking-publish-snippet') as HTMLTextAreaElement;
      expect(embed.value).toContain('title="Peștera Demo Mare"');
    });
  });

  it('lists a live link without its token, because the list is answered without one', () => {
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          expiresAt: '2026-10-01T10:00:00Z',
        },
      ],
      error: null,
    };
    view();

    expect(screen.getByTestId(`trip-tracking-publish-share-${SHARE}`)).toBeInTheDocument();
    expect(screen.getByTestId('trip-tracking-publish-list').textContent).not.toContain(TOKEN);
  });

  it('leaves a link somebody already took back off the list', () => {
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: '2026-09-14T11:00:00Z',
          expiresAt: '2026-10-01T10:00:00Z',
        },
      ],
      error: null,
    };
    view();

    expect(screen.queryByTestId(`trip-tracking-publish-share-${SHARE}`)).toBeNull();
    expect(screen.getByText(/This trip is not published/)).toBeInTheDocument();
  });

  it('takes a link back, and stops showing an address that now opens nothing', async () => {
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          expiresAt: '2026-10-01T10:00:00Z',
        },
      ],
      error: null,
    };
    view();
    await mintThroughConfirmation();
    await waitFor(() => expect(screen.getByTestId('trip-tracking-publish-link')).toBeVisible());

    fireEvent.click(screen.getByTestId(`trip-tracking-publish-revoke-${SHARE}`));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));

    await waitFor(() =>
      expect(revoke).toHaveBeenCalledWith({
        tripLogId: 'trip-1',
        shareId: SHARE,
      }),
    );
    await waitFor(() => expect(screen.queryByTestId('trip-tracking-publish-link')).toBeNull());
  });

  it('keeps a link it just minted when a different one is taken back', async () => {
    // Rotation is what the panel invites: mint the new link, hand it out, then take the old one
    // back. Clearing the address on any revoke destroys the new token before it has been pasted
    // anywhere — the server keeps only a hash, so nothing can produce it again and the whole
    // exercise has to be repeated with a third link.
    const OLD = '99999999-9999-9999-9999-999999999999';
    shares = {
      data: [
        {
          id: OLD,
          createdBy: 'user-1',
          createdAt: '2026-09-13T10:00:00Z',
          revokedAt: null,
          expiresAt: '2026-10-01T10:00:00Z',
        },
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          expiresAt: '2026-10-01T10:00:00Z',
        },
      ],
      error: null,
    };
    view();
    await mintThroughConfirmation();
    await waitFor(() => expect(screen.getByTestId('trip-tracking-publish-link')).toBeVisible());

    fireEvent.click(screen.getByTestId(`trip-tracking-publish-revoke-${OLD}`));
    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));

    await waitFor(() =>
      expect(revoke).toHaveBeenCalledWith({
        tripLogId: 'trip-1',
        shareId: OLD,
      }),
    );
    const link = screen.getByTestId('trip-tracking-publish-link') as HTMLInputElement;
    expect(link.value).toBe(`${window.location.origin}/shared/trips/${TOKEN}`);
    expect(screen.getByTestId('trip-tracking-publish-snippet')).toBeVisible();
  });

  /**
   * A link is not called "Live" when nothing is open, and is when something is.
   *
   * <b>The failure: the ordinary ending of a publication was the one this list could not see.</b>
   * A row carries when it was created, whether it was revoked and when it runs out — and a
   * publication also ends when the watch closes, which is how nearly every real one ends, and when
   * the trip's cave stops being publishable. So the panel that is an administrator's only account
   * of what is published went on showing a blue "Live" and "Works until <a fortnight away>" while
   * every follower got a 404, and disagreed with the banner in the same tab, which does consult
   * the watch and disappears.
   *
   * Both halves in one test, over the same row: what differs between them is the server's answer
   * and nothing else, so what is read here is that answer rather than the presence of a row.
   */
  it('does not call a link live when the trip is no longer published', () => {
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          // Inside its own window: the only thing that has ended this publication is the trip.
          expiresAt: '2099-01-01T00:00:00Z',
        },
      ],
      error: null,
    };

    const open = view(true, true, true);
    expect(screen.getByTestId(`trip-tracking-publish-status-${SHARE}`)).toHaveTextContent('Live');
    expect(screen.getByTestId(`trip-tracking-publish-expires-${SHARE}`)).toHaveTextContent(
      /Works until/,
    );
    open.unmount();

    view(true, true, false);
    expect(screen.getByTestId(`trip-tracking-publish-status-${SHARE}`)).not.toHaveTextContent(
      'Live',
    );
    const dormant = screen.getByTestId(`trip-tracking-publish-expires-${SHARE}`);
    expect(dormant).toHaveTextContent(/opens nothing at the moment/);
    // And why, without denying a grace period where one is kept: the page then answers past the
    // closing of the watch for a while, so "only while the watch is running" is not the rule.
    expect(dormant).toHaveTextContent(
      /while the watch is running — and through any grace period this installation keeps after its closing/,
    );
    expect(dormant).not.toHaveTextContent(/only while the watch is running/);
    // Still listed, and still revocable. A closed watch can be armed again and a protection can be
    // lifted, so this is the link somebody may well want to take back before it answers again —
    // and a row that had been hidden could not be taken back at all.
    expect(screen.getByTestId(`trip-tracking-publish-revoke-${SHARE}`)).toBeInTheDocument();
  });

  it('says which refusal a mint met, in words somebody can act on', async () => {
    const { ApiError } = await import('../../api/client.ts');
    mint.mockRejectedValue(new ApiError(409, 'tracking.publication_refused_protected'));
    view();

    await mintThroughConfirmation();

    expect(await screen.findByText(/protected coordinates/)).toBeInTheDocument();
    expect(screen.queryByTestId('trip-tracking-publish-minted')).toBeNull();
  });

  it('does not draw a failed read of the list as a trip nobody published', async () => {
    shares = { data: undefined, error: new Error('nope') };
    view();

    expect(screen.getByText(/could not be read/)).toBeInTheDocument();
    expect(screen.queryByText(/This trip is not published/)).toBeNull();
  });

  /**
   * Replacing a link is one act, and its answer is treated exactly like a mint's: the fresh
   * address is on screen at once, because it is the only copy there will ever be.
   *
   * The notice is worded apart from a first publication's, and that is asserted rather than left
   * to the eye — after a replacement there is an old address somewhere that has just died, and
   * the sentence saying so is the only thing telling the reader to go and change it.
   */
  it('replaces a link in one act and shows the fresh address, once, saying the old one is dead', async () => {
    const FRESH = '33333333-3333-3333-3333-333333333333';
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          expiresAt: '2026-10-01T10:00:00Z',
        },
      ],
      error: null,
    };
    replace.mockResolvedValue({
      id: FRESH,
      token: 'fresh-TOKEN_9',
      createdAt: '2026-09-14T12:00:00Z',
      expiresAt: '2026-10-01T10:00:00Z',
      protectedCaveWithinSurveyBounds: false,
    });
    view();

    fireEvent.click(screen.getByTestId(`trip-tracking-publish-replace-${SHARE}`));
    // The confirmation says what goes with it before anything is sent.
    expect(await screen.findByText(/old address stops answering at once/)).toBeInTheDocument();
    expect(replace).not.toHaveBeenCalled();
    // The confirming button carries the act's own name, as the row's does, so it is found inside
    // the confirmation rather than by name alone.
    fireEvent.click(
      within(screen.getByRole('tooltip')).getByRole('button', {
        name: 'Replace link',
      }),
    );

    await waitFor(() =>
      expect(replace).toHaveBeenCalledWith({
        tripLogId: 'trip-1',
        shareId: SHARE,
      }),
    );
    await waitFor(() =>
      expect(screen.getByTestId('trip-tracking-publish-link')).toHaveValue(
        `${window.location.origin}/shared/trips/fresh-TOKEN_9`,
      ),
    );
    expect(screen.getByTestId('trip-tracking-publish-minted')).toHaveTextContent(
      /The new address is ready/,
    );
    expect(screen.getByTestId('trip-tracking-publish-minted-once')).toHaveTextContent(
      /old address no longer answers/,
    );
    // Nothing was published that was not published a moment ago, so nothing was minted.
    expect(mint).not.toHaveBeenCalled();
    expect(screen.queryByTestId('trip-tracking-publish-bounds-warning')).toBeNull();
  });

  it('says so when the link to replace was taken back by somebody else in the meantime', async () => {
    const { ApiError } = await import('../../api/client.ts');
    shares = {
      data: [
        {
          id: SHARE,
          createdBy: 'user-1',
          createdAt: '2026-09-14T10:00:00Z',
          revokedAt: null,
          expiresAt: '2026-10-01T10:00:00Z',
        },
      ],
      error: null,
    };
    replace.mockRejectedValue(new ApiError(409, 'tracking.share_revoked'));
    view();

    fireEvent.click(screen.getByTestId(`trip-tracking-publish-replace-${SHARE}`));
    fireEvent.click(
      within(await screen.findByRole('tooltip')).getByRole('button', {
        name: 'Replace link',
      }),
    );

    expect(await screen.findByText(/already been taken back/)).toBeInTheDocument();
    expect(screen.queryByTestId('trip-tracking-publish-minted')).toBeNull();
  });

  /**
   * The warning about a protected neighbour is the server's and is shown only when it was sent.
   *
   * Both halves in one test: a warning that is always on screen is one nobody reads, and one that
   * never appears passes any assertion that it is absent.
   */
  it('warns beside a fresh address when the server says a protected cave stands in the survey’s area', async () => {
    const plain = view();
    await mintThroughConfirmation();
    await waitFor(() => expect(screen.getByTestId('trip-tracking-publish-link')).toBeVisible());
    expect(screen.queryByTestId('trip-tracking-publish-bounds-warning')).toBeNull();
    plain.unmount();

    mint.mockResolvedValue({
      id: SHARE,
      token: TOKEN,
      createdAt: '2026-09-14T10:00:00Z',
      expiresAt: '2026-10-01T10:00:00Z',
      protectedCaveWithinSurveyBounds: true,
    });
    view();
    await mintThroughConfirmation();

    const warning = await screen.findByTestId('trip-tracking-publish-bounds-warning');
    expect(warning).toHaveTextContent(/check by position only/);
    expect(warning).toHaveTextContent(/cannot see inside the survey file/);
    // A warning and not a refusal: the address is there beside it.
    expect(screen.getByTestId('trip-tracking-publish-link')).toBeVisible();
  });
});
