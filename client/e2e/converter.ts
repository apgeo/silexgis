// SPDX-License-Identifier: AGPL-3.0-or-later
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';

/**
 * Why a spec about converted documents skips, or null when it may run. The application has to be
 * started knowing where its converter would be, which the ordinary browser run does not do.
 */
export const noConverterBecause: string | null = process.env.SILEXGIS_E2E_CONVERTER_PORT
  ? null
  : 'runs through scripts/e2e-write-up-pdf.mjs, which configures a document converter';

/** What the stand-in hands back for every document: a portable document of one empty page. */
export const CONVERTED = Buffer.from(
  [
    '%PDF-1.4',
    '1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj',
    '2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj',
    '3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]>>endobj',
    'trailer<</Root 1 0 R>>',
    '%%EOF',
    '',
  ].join('\n'),
  'latin1',
);

/** A document the stand-in was sent: the name it came under, and whether it is a zip package. */
export interface Sent {
  name: string;
  isPackage: boolean;
}

/**
 * A stand-in for the installation's conversion service, answering the two requests the application
 * makes of one: whether it is well, and one document in for one portable document out.
 */
export async function startConverter() {
  const sent: Sent[] = [];
  const server = createServer((request, response) => {
    if (request.method === 'GET' && request.url === '/health') {
      response.writeHead(200, { 'content-type': 'application/json' }).end('{"status":"up"}');
      return;
    }

    if (request.method !== 'POST' || request.url !== '/forms/libreoffice/convert') {
      response.writeHead(404).end();
      return;
    }

    const parts: Buffer[] = [];
    request.on('data', (part: Buffer) => parts.push(part));
    request.on('end', () => {
      // One file in a multipart form: its headers, a blank line, and then the bytes.
      const body = Buffer.concat(parts);
      const headersEnd = body.indexOf('\r\n\r\n');
      const headers = body.subarray(0, headersEnd).toString('utf8');
      sent.push({
        name: /filename="?([^";\r\n]+)/.exec(headers)?.[1] ?? '',
        isPackage: body.subarray(headersEnd + 4, headersEnd + 8).equals(Buffer.from('PK\x03\x04', 'latin1')),
      });
      response.writeHead(200, { 'content-type': 'application/pdf' }).end(CONVERTED);
    });
  });

  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(Number(process.env.SILEXGIS_E2E_CONVERTER_PORT), '127.0.0.1', resolve);
  });
  return {
    sent,
    port: (server.address() as AddressInfo).port,
    stop: () =>
      new Promise<void>((resolve) => {
        server.close(() => resolve());
        // The application keeps its connections open; a service that is gone has none.
        server.closeAllConnections();
      }),
  };
}
