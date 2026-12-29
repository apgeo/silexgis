// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useState } from 'react';
import { sendAsTheAccount } from '../../../api/client.ts';

export interface AccountFile {
  /** An address of this page's own for the file, until the asking component goes away. */
  url: string | null;
  failed: boolean;
}

const NOTHING: AccountFile = { url: null, failed: false };

/**
 * A file behind a signed-in route, as an address a viewer can read. The viewers read a file by a
 * plain address, and a build's files have none that opens by itself; so it is read here as the
 * account, and handed over as an address that exists in this page only and is given up with it.
 */
export function useAccountFile(address: string | null): AccountFile {
  const [held, setHeld] = useState<{ address: string | null; file: AccountFile }>({ address, file: NOTHING });
  useEffect(() => {
    if (address === null) {
      return;
    }
    const stop = new AbortController();
    let made: string | null = null;
    void (async () => {
      try {
        const answer = await sendAsTheAccount(address, { signal: stop.signal });
        const bytes = answer.ok ? await answer.blob() : null;
        if (stop.signal.aborted) {
          return;
        }
        made = bytes === null ? null : URL.createObjectURL(bytes);
        setHeld({ address, file: { url: made, failed: made === null } });
      } catch {
        if (!stop.signal.aborted) {
          setHeld({ address, file: { url: null, failed: true } });
        }
      }
    })();
    return () => {
      stop.abort();
      if (made !== null) {
        URL.revokeObjectURL(made);
      }
    };
  }, [address]);
  return held.address === address ? held.file : NOTHING;
}
