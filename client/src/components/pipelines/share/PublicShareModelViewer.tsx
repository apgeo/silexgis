// SPDX-License-Identifier: AGPL-3.0-or-later
import CaveViewPanel from '../../caveview/CaveViewPanel.tsx';

interface PublicShareModelViewerProps {
  token: string;
  slug: string;
  fileName: string;
}

/**
 * A shared survey model drawn in the browser, on the page of a public share.
 *
 * Whoever opened that page has no account and holds one address, so the viewer reads one thing of the
 * installation: the shared file, at the share's own route, which decides at every request whether
 * the share is still open. The address is the page's own rather than the one the server printed for
 * copying, which names the installation as its operator does and may be another origin here.
 *
 * A survey may name its coordinate system, which the viewer would look up at a route that needs an
 * account. It is told there is none: the model is drawn in its own coordinates, without a map.
 *
 * Imported only when somebody asks to see a model, so the page itself carries none of this.
 */
export default function PublicShareModelViewer({ token, slug, fileName }: PublicShareModelViewerProps) {
  return (
    <CaveViewPanel
      key={slug}
      fileUrl={`/api/v1/public/builds/${encodeURIComponent(token)}/files/${encodeURIComponent(slug)}`}
      fileName={fileName}
      crsLookup={noCoordinateSystem}
      // Never the only thing under a thumb: the viewer takes every gesture that begins inside it.
      height="min(480px, 60dvh)"
      toolbar
    />
  );
}

const noCoordinateSystem = () => Promise.resolve(null);
