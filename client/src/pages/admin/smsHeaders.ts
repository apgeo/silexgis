// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * The extra headers as typed, one "Name: value" to a line.
 *
 * Null when nothing was typed, which a save reads as "leave the stored ones alone"; undefined when
 * a line is not a header. What is typed replaces the stored set whole, and a name with nothing
 * after it is a header not to send, so that a set can be emptied by naming one of its headers.
 */
export function headersFromText(text: string | undefined): Record<string, string> | null | undefined {
  const lines = (text ?? '').split('\n').map((line) => line.trim()).filter((line) => line !== '');
  if (lines.length === 0) {
    return null;
  }
  const headers: Record<string, string> = {};
  for (const line of lines) {
    const colon = line.indexOf(':');
    const name = line.slice(0, Math.max(colon, 0)).trim();
    // The characters a header name may be written with; anything else is refused by the gateway's
    // client only when a message is due, which is too late to say so.
    if (!/^[A-Za-z0-9!#$%&'*+.^_`|~-]+$/.test(name)) {
      return undefined;
    }
    const value = line.slice(colon + 1).trim();
    if (value !== '') {
      headers[name] = value;
    }
  }
  return headers;
}
