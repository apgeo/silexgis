// SPDX-License-Identifier: AGPL-3.0-or-later
import { afterEach, describe, expect, it, vi } from 'vitest';

vi.mock('../auth/auth.tsx', () => ({ userManager: { getUser: () => Promise.resolve(null) } }));
const { default: i18n } = await import('../i18n');
const {
  DownloadError,
  fileNameFromDisposition,
  downloadFile,
  downloadFileForm,
  downloadFilePostWithHeaders,
  expeditionReportUrl,
  geofileListExportUrl,
  reportPdfRefusal,
  saveBlob,
  tripReportDownloadUrl,
  tripReportUrl,
} = await import('./download.ts');

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe('saveBlob', () => {
  it('saves the file under its name through a link in the document, and lets the file go only later', () => {
    vi.useFakeTimers();
    const created = vi.fn(() => 'blob:movie');
    const revoked = vi.fn();
    URL.createObjectURL = created;
    URL.revokeObjectURL = revoked;
    const clicked: { download: string; href: string; attached: boolean }[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicked.push({ download: this.download, href: this.href, attached: this.isConnected });
    });
    const file = new Blob(['GIF89a'], { type: 'image/gif' });

    saveBlob(file, 'silexgis-alpha-2026-09-29.gif');

    expect(created).toHaveBeenCalledWith(file);
    expect(clicked).toEqual([{ download: 'silexgis-alpha-2026-09-29.gif', href: 'blob:movie', attached: true }]);
    expect(document.querySelector('a[download]')).toBeNull();
    // Still readable while the browser is saving it.
    expect(revoked).not.toHaveBeenCalled();
    vi.advanceTimersByTime(60_000);
    expect(revoked).toHaveBeenCalledWith('blob:movie');
  });
});

describe('fileNameFromDisposition', () => {
  /**
   * The server sends a name twice when it holds letters outside plain ASCII: a plain one in which
   * each such letter is replaced, and an encoded one carrying it as written. The saved file takes
   * the one as written.
   */
  it('reads the encoded name first, so a Romanian title keeps its letters', () => {
    expect(
      fileNameFromDisposition(
        "attachment; filename=\"Raportul turei - Pe_tera Mare - 2026-07-04 - 1a2b3c4d.docx\"; " +
          "filename*=UTF-8''Raportul%20turei%20-%20Pe%C8%99tera%20Mare%20-%202026-07-04%20-%201a2b3c4d.docx",
      ),
    ).toBe('Raportul turei - Peștera Mare - 2026-07-04 - 1a2b3c4d.docx');
  });

  it('reads a plain name, quoted or not, and gives null for none', () => {
    expect(fileNameFromDisposition('attachment; filename="Trip report - Cave - 2026-07-04 - 1a2b3c4d.docx"')).toBe(
      'Trip report - Cave - 2026-07-04 - 1a2b3c4d.docx',
    );
    expect(fileNameFromDisposition('attachment; filename=coordinates.csv')).toBe('coordinates.csv');
    expect(fileNameFromDisposition('attachment')).toBeNull();
    expect(fileNameFromDisposition(null)).toBeNull();
  });
});

describe('downloadFileForm', () => {
  /**
   * A form's content type carries the boundary between its parts, and only the browser knows
   * what boundary it wrote. Setting the header by hand would announce a form whose parts the
   * server cannot find — so the form goes exactly as it is and the header is left alone.
   */
  it('posts the form as it is, leaves its content type to the browser, and saves what comes back', async () => {
    const fetched = vi.fn(
      async (_request: Request) =>
        new Response(new Blob(['a document']), {
          status: 200,
          headers: { 'content-disposition': 'attachment; filename="trip-report-1a2b3c4d-20261006.docx"' },
        }),
    );
    vi.stubGlobal('fetch', fetched);
    URL.createObjectURL = vi.fn(() => 'blob:document');
    URL.revokeObjectURL = vi.fn();
    const saved: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      saved.push(this.download);
    });
    const form = new FormData();
    form.append('map', new Blob(['a picture'], { type: 'image/png' }), 'map.png');

    await downloadFileForm('/api/v1/trip-logs/t/report/download?', form);

    const [request] = fetched.mock.calls[0];
    expect(new URL(request.url).pathname).toBe('/api/v1/trip-logs/t/report/download');
    expect(request.method).toBe('POST');
    // The browser wrote the type, with the boundary between the parts in it.
    expect(request.headers.get('Content-Type')).toMatch(/^multipart\/form-data; boundary=/);
    expect(await request.text()).toContain('name="map"');
    expect(saved).toEqual(['trip-report-1a2b3c4d-20261006.docx']);
  });

  it('hands a refusal back with the server’s own code, so a caller can tell what was refused', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(
        async () =>
          new Response(JSON.stringify({ status: 400, code: 'trip_report.map_too_large' }), {
            status: 400,
            headers: { 'content-type': 'application/problem+json' },
          }),
      ),
    );

    await expect(downloadFileForm('/api/v1/trip-logs/t/report/download?', new FormData())).rejects.toMatchObject({
      name: 'DownloadError',
      status: 400,
      code: 'trip_report.map_too_large',
    });
  });
});

describe('downloadFilePostWithHeaders', () => {
  /**
   * A route that writes a file can say something about it beside it — how much of what was asked
   * for went in — and says it in headers, the body being the file. The caller gets them back.
   */
  it('posts the body as JSON, saves the file under the server\'s name and answers its headers', async () => {
    const fetched = vi.fn(
      async (_request: Request) =>
        new Response(new Blob(['a zip']), {
          status: 200,
          headers: {
            'content-disposition': 'attachment; filename="round-the-cave-blender.zip"',
            'X-SilexGis-Bundle-Walls': '2',
            'X-SilexGis-Bundle-Not-Drawn': '1',
          },
        }),
    );
    vi.stubGlobal('fetch', fetched);
    URL.createObjectURL = vi.fn(() => 'blob:bundle');
    URL.revokeObjectURL = vi.fn();
    const saved: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      saved.push(this.download);
    });

    const headers = await downloadFilePostWithHeaders('/api/v1/flybys/blender-bundle', { frames: [[1, 2]] });

    const [request] = fetched.mock.calls[0];
    expect(request.method).toBe('POST');
    expect(request.headers.get('Content-Type')).toBe('application/json');
    expect(await request.json()).toEqual({ frames: [[1, 2]] });
    expect(saved).toEqual(['round-the-cave-blender.zip']);
    expect(headers.get('X-SilexGis-Bundle-Walls')).toBe('2');
    expect(headers.get('X-SilexGis-Bundle-Not-Drawn')).toBe('1');
  });

  it('is called off by its signal, and a refusal comes back with the server\'s code', async () => {
    const calledOff = new AbortController();
    const fetched = vi.fn(async (request: Request) => {
      if (request.signal.aborted) {
        throw new DOMException('The request was called off.', 'AbortError');
      }
      return new Response(JSON.stringify({ code: 'flyby_bundle.nothing_to_draw' }), {
        status: 422,
        headers: { 'content-type': 'application/problem+json' },
      });
    });
    vi.stubGlobal('fetch', fetched);

    const refused = await downloadFilePostWithHeaders('/api/v1/flybys/blender-bundle', {}).catch((error: unknown) => error);
    expect(refused).toBeInstanceOf(DownloadError);
    expect((refused as InstanceType<typeof DownloadError>).code).toBe('flyby_bundle.nothing_to_draw');

    calledOff.abort();
    await expect(downloadFilePostWithHeaders('/api/v1/flybys/blender-bundle', {}, calledOff.signal)).rejects.toMatchObject({
      name: 'AbortError',
    });
  });
});

describe('the language a download asks in', () => {
  /**
   * A downloaded file can carry words the server writes, picked by this header. A plain fetch
   * sends the language the browser was installed in, which is not the one the reader chose here:
   * the file and the page it was taken from would then be worded in two languages.
   */
  it('is the one the reader chose in the application, on a plain download and on one that sends a form', async () => {
    const fetched = vi.fn(
      async (_request: Request) =>
        new Response(new Blob(['a document']), {
          status: 200,
          headers: { 'content-disposition': 'attachment; filename="trip-report.docx"' },
        }),
    );
    vi.stubGlobal('fetch', fetched);
    URL.createObjectURL = vi.fn(() => 'blob:document');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    const before = i18n.resolvedLanguage ?? i18n.language;

    try {
      await i18n.changeLanguage('ro');
      await downloadFile('/api/v1/trip-logs/t/report?');
      await i18n.changeLanguage('en');
      await downloadFileForm('/api/v1/trip-logs/t/report/download?', new FormData());
    } finally {
      await i18n.changeLanguage(before);
    }

    const asked = fetched.mock.calls.map(([request]) => [
      request.method,
      request.headers.get('Accept-Language'),
    ]);
    expect(asked).toEqual([
      ['GET', 'ro'],
      ['POST', 'en'],
    ]);
  });
});

describe('a write-up’s download address', () => {
  it('names a format only when a PDF is asked for, so the plain request stays what it was', () => {
    expect(tripReportUrl('t1')).toBe('/api/v1/trip-logs/t1/report?');
    expect(tripReportUrl('t1', 'layout-7', 'docx')).toBe('/api/v1/trip-logs/t1/report?templateId=layout-7');
    expect(tripReportUrl('t1', 'layout-7', 'pdf')).toBe(
      '/api/v1/trip-logs/t1/report?templateId=layout-7&format=pdf',
    );
    expect(tripReportDownloadUrl('t1', undefined, 'pdf')).toBe(
      '/api/v1/trip-logs/t1/report/download?format=pdf',
    );
    expect(expeditionReportUrl('c1')).toBe('/api/v1/expeditions/c1/report?');
    expect(expeditionReportUrl('c1', undefined, 'pdf')).toBe('/api/v1/expeditions/c1/report?format=pdf');
  });
});

describe('reportPdfRefusal', () => {
  it('words each refusal that is about the PDF, and no other failure', () => {
    expect(reportPdfRefusal(new DownloadError(503, { code: 'report.pdf_no_answer' }))).toBe(
      'trips.report.pdfNoAnswer',
    );
    expect(reportPdfRefusal(new DownloadError(503, { code: 'report.pdf_refused' }))).toBe(
      'trips.report.pdfRefused',
    );
    expect(reportPdfRefusal(new DownloadError(409, { code: 'report.pdf_unavailable' }))).toBe(
      'trips.report.pdfUnavailable',
    );
    // The write-up itself refused, or something that is not a refusal at all: not this one's to word.
    expect(reportPdfRefusal(new DownloadError(404, { code: 'trip_log.not_found' }))).toBeUndefined();
    expect(reportPdfRefusal(new Error('offline'))).toBeUndefined();
  });
});

describe('geofileListExportUrl', () => {
  it('carries the list question and leaves out what is empty', () => {
    expect(geofileListExportUrl('geojson', { search: 'cave', filter: 'abc' })).toBe(
      '/api/v1/geofiles/export?format=geojson&search=cave&filter=abc',
    );
    expect(geofileListExportUrl('csv', { search: '', filter: undefined })).toBe('/api/v1/geofiles/export?format=csv');
  });
});
