// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { EditOutlined, LinkOutlined, MinusCircleOutlined, StarFilled, StarOutlined } from '@ant-design/icons';
import { Alert, App, Breadcrumb, Flex, Spin, Tooltip, Typography, theme } from 'antd';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import ReadFailedResult from '../../components/ReadFailedResult.tsx';
import { readFailureEndsPage } from '../../components/readFailure.ts';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  hasAccessAction,
  useAlbum,
  useCapabilities,
  usePhotos,
  useRemoveAlbumItem,
  useAddAlbumItems,
  useReorderAlbum,
  useSetAlbumCover,
} from '../../api/hooks.ts';
import Lightbox from '../../components/gallery/Lightbox.tsx';
import PhotoCreditDrawer from '../../components/gallery/PhotoCreditDrawer.tsx';
import PhotoGrid from '../../components/gallery/PhotoGrid.tsx';
import {
  placementForDrop, placementForStep, reorder, type Placement,
} from '../../components/gallery/albumOrdering.ts';
import { viewPhoto } from '../../components/gallery/photoView.ts';

/**
 * How many pictures one request returns — the largest page the server will serve.
 *
 * An album may hold more than this, so what is drawn can be the first page of a longer album.
 * That is said on screen rather than left to look like the whole thing: arranging what you can
 * see while the rest is silently absent is how somebody moves a picture to "the end" and finds
 * it in the middle.
 */
const PageSize = 500;

/**
 * One album, in its own order, arrangeable.
 *
 * <p>
 * This is the page an album exists for. The gallery can already be filtered to an album, and that
 * shows the same pictures — but a filtered listing is something you look through, and an album is
 * something somebody made: the order carries meaning, the cover is how it is recognised, and
 * neither is expressible as a filter.
 * </p>
 * <p>
 * Ordering is sent one move at a time rather than as a list of positions, so two people tidying
 * the same album do not overwrite each other wholesale. The grid redraws before the server
 * answers and re-reads afterwards, which is what makes a drag feel like moving a picture rather
 * than like submitting a form.
 * </p>
 */
export default function AlbumDetailPage() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { token } = theme.useToken();
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const { data: capabilities } = useCapabilities();
  const canRead = hasAccessAction(capabilities?.domains.documents, 'read');
  const canWrite = hasAccessAction(capabilities?.domains.documents, 'write');

  const {
    data: album,
    isPending: albumPending,
    isError: albumFailed,
    error: albumError,
    refetch: refetchAlbum,
  } = useAlbum(id);
  const photosQuery = usePhotos({ albumId: id, pageSize: PageSize }, canRead && Boolean(id));
  const reorderAlbum = useReorderAlbum();
  const setCover = useSetAlbumCover();
  const removeItem = useRemoveAlbumItem();
  const addItems = useAddAlbumItems();

  const [openIndex, setOpenIndex] = useState<number | null>(null);
  const [editing, setEditing] = useState<string | null>(null);
  // The order drawn while a move is in flight. Waiting for the round trip would show the picture
  // snapping back to where it was, which reads as the drag having failed.
  const [pending, setPending] = useState<string[] | null>(null);

  if (capabilities && !canRead) {
    return <Alert type="error" showIcon title={t('admin.forbidden')} style={{ margin: 16 }} />;
  }

  // Being refused the gallery is one thing, an album that is not there another, and a read that
  // did not land a third: only the first is a matter of rights, and a dropped connection reported
  // as "you may not" sends somebody to ask for access they already hold.
  if (readFailureEndsPage(albumFailed, album, albumError)) {
    return (
      <ReadFailedResult
        error={albumError}
        onRetry={() => void refetchAlbum()}
        notFoundTitle={t('gallery.albumNotFound')}
        notFoundDetail={t('gallery.albumNotFoundDetail')}
        actions={<Button onClick={() => void navigate('/gallery')}>{t('common.back')}</Button>}
      />
    );
  }

  if (!capabilities || albumPending || !album) {
    return <Spin style={{ display: 'block', marginTop: '20vh' }} />;
  }

  // Narrowed to what the grid and the viewer take: the listing nests a caption under a credit,
  // and both components read the flat shape.
  const serverPhotos = (photosQuery.data?.items ?? []).map(viewPhoto);
  const order = pending ?? serverPhotos.map((photo) => photo.documentId);
  // Sorted by the overlay rather than re-sorted from it: an id in the overlay that is no longer in
  // the album (somebody else removed it) simply finds nothing and drops out.
  const photos = order
    .map((documentId) => serverPhotos.find((photo) => photo.documentId === documentId))
    .filter((photo) => photo !== undefined);

  const move = async (movedId: string, placement: Placement | null) => {
    if (!placement || !id) {
      return;
    }

    setPending(reorder(order, movedId, placement));
    try {
      await reorderAlbum.mutateAsync({
        id,
        documentId: movedId,
        afterDocumentId: placement.afterId,
      });
      // Awaited before the overlay goes, so the grid never flickers through the old order.
      await photosQuery.refetch();
    } catch {
      message.error(t('common.saveFailed'));
    } finally {
      setPending(null);
    }
  };

  const makeCover = async (albumId: string, documentId: string) => {
    try {
      await setCover.mutateAsync({ id: albumId, documentId });
    } catch {
      message.error(t('common.saveFailed'));
    }
  };

  const remove = async (documentId: string) => {
    if (!id) {
      return;
    }

    try {
      await removeItem.mutateAsync({ id, documentId });
    } catch {
      message.error(t('common.saveFailed'));
      return;
    }

    const notice = `album-remove-${documentId}`;
    message.success({
      key: notice,
      duration: 8,
      content: (
        <>
          {t('gallery.removedFromAlbum')}{' '}
          <Button size="small" type="link" onClick={() => void putBack(documentId, notice)}>
            {t('gallery.undoRemove')}
          </Button>
        </>
      ),
    });
  };

  // Puts a picture taken out by mistake back. It returns at the end of the album: the server
  // appends what is added, and the order it had is not kept anywhere once it is out.
  const putBack = async (documentId: string, notice: string) => {
    if (!id) {
      return;
    }
    message.destroy(notice);
    try {
      await addItems.mutateAsync({ id, documentIds: [documentId] });
      message.success(t('gallery.putBackInAlbum'));
    } catch {
      message.error(t('common.saveFailed'));
    }
  };

  return (
    <div style={{ padding: 24, height: '100%', overflow: 'auto' }}>
      <Breadcrumb
        style={{ marginBottom: 8 }}
        items={[{ title: <Link to="/albums">{t('gallery.albums')}</Link> }, { title: album.title }]}
      />

      <Flex justify="space-between" align="flex-start" style={{ marginBottom: 16 }}>
        <div>
          <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0, marginBottom: 4 }}>
            {album.title}
          </Typography.Title>
          {/* The same words the album's card uses: a link that opens the album to anybody is the
              one fact about it a member should not have to go back to the list to find. */}
          {album.hasActiveShare && (
            <Typography.Text type="success" data-testid="album-shared-by-link">
              <LinkOutlined /> {t('gallery.sharedByLink')}
            </Typography.Text>
          )}
          {album.description && (
            <Typography.Paragraph type="secondary" style={{ marginBottom: 0 }}>
              {album.description}
            </Typography.Paragraph>
          )}
        </div>
        <Link to={`/gallery?albumId=${album.id}`}>
          <Button>{t('gallery.openInGallery')}</Button>
        </Link>
      </Flex>

      {/* Pictures are added from the gallery, where they can be chosen; an empty album that only
          said so left the reader to find the way there on their own. */}
      {canWrite && photos.length === 0 && !photosQuery.isPending && !photosQuery.isError && (
        <Link to="/gallery" data-testid="album-add-photos" style={{ display: 'inline-block', marginBottom: 12 }}>
          <Button type="primary">{t('gallery.albumAddPhotos')}</Button>
        </Link>
      )}

      {canWrite && photos.length > 1 && (
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 12 }}
          title={t('gallery.arrangeHint')}
        />
      )}

      {/* Said rather than implied. Arranging what is on screen while the rest of the album is
          silently absent is how somebody moves a picture to "the end" and finds it in the
          middle. */}
      {(photosQuery.data?.totalItems ?? 0) > photos.length && (
        <Alert
          type="warning"
          showIcon
          style={{ marginBottom: 12 }}
          title={t('gallery.albumPartial', {
            shown: photos.length,
            total: photosQuery.data?.totalItems ?? 0,
          })}
        />
      )}

      <ReadFailedAlert
        error={photosQuery.error}
        isError={photosQuery.isError}
        held={photosQuery.data !== undefined}
        onRetry={photosQuery.refetch}
        title={t('gallery.albumPhotosLoadFailed')}
        testId="album-photos-load-failed"
      />

      {photosQuery.isError && photosQuery.data === undefined ? null : photosQuery.isPending ? (
        <Spin style={{ display: 'block', marginTop: '15vh' }} />
      ) : (
        <PhotoGrid
          photos={photos}
          emptyText={t('gallery.albumEmpty')}
          onOpen={(documentId) => setOpenIndex(photos.findIndex((p) => p.documentId === documentId))}
          arrange={
            canWrite
              ? {
                  onDrop: (movedId, targetId) =>
                    void move(movedId, placementForDrop(order, movedId, targetId)),
                  onStep: (documentId, direction) =>
                    void move(documentId, placementForStep(order, documentId, direction)),
                }
              : undefined
          }
          renderExtra={
            canWrite
              ? (photo) => (
                  <>
                    <Tooltip title={t('gallery.makeCover')}>
                      <Button
                        size="small"
                        type="text"
                        aria-label={t('gallery.makeCover')}
                        // Which picture is the cover, stated on the element rather than left to
                        // be read off an icon's shape — the star is the only thing that changes,
                        // and "which icon is this" is not a question worth asking of the DOM.
                        data-cover={album.coverDocumentId === photo.documentId}
                        icon={
                          album.coverDocumentId === photo.documentId ? (
                            <StarFilled style={{ color: token.colorWarning }} />
                          ) : (
                            <StarOutlined />
                          )
                        }
                        onClick={() => void makeCover(album.id, photo.documentId)}
                      />
                    </Tooltip>
                    <Tooltip title={t('gallery.editCredit')}>
                      <Button
                        size="small"
                        type="text"
                        aria-label={t('gallery.editCredit')}
                        icon={<EditOutlined />}
                        onClick={() => setEditing(photo.documentId)}
                      />
                    </Tooltip>
                    {/* Takes the picture out of the album and nothing more. Deleting a
                        photograph is a different act, reachable from the gallery. */}
                    <Tooltip title={t('gallery.removeFromAlbum')}>
                      <Button
                        size="small"
                        type="text"
                        aria-label={t('gallery.removeFromAlbum')}
                        icon={<MinusCircleOutlined />}
                        onClick={() => void remove(photo.documentId)}
                      />
                    </Tooltip>
                  </>
                )
              : undefined
          }
        />
      )}

      <Lightbox
        photos={photos}
        index={openIndex}
        onClose={() => setOpenIndex(null)}
        onIndexChange={setOpenIndex}
        onEdit={canWrite ? setEditing : undefined}
      />

      <PhotoCreditDrawer documentId={editing} onClose={() => setEditing(null)} />
    </div>
  );
}
