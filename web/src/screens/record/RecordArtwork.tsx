import { useEffect, useRef, useState, type TouchEvent } from 'react';
import { ChevronLeft, ChevronRight } from 'lucide-react';
import type { RecordView } from '../../api';
import { ArtworkImage, Badge, Dialog, IconButton } from '../../components';
import { coverOf, imageFieldsOf, singleImageOf, type ImageFieldSpec } from '../../lib/artwork';
import { documentTitle } from '../../lib/records';
import type { GalleryViewer } from './useGalleryViewer';
import { ReportImageButton } from '../reports/ReportActions';
import './RecordArtwork.css';

// Artwork on record pages. The server leaves image fields out while artwork is off and drops hidden images, so the
// page shows whatever the published document still names. A missing file shows a neutral placeholder and never
// hides the record's text.

/** The cover in a video's header, which opens the gallery viewer. */
export function VideoCover({
  record,
  onOpen,
}: {
  record: RecordView;
  onOpen: (id: string) => void;
}) {
  const cover = coverOf(record.document);
  if (!cover) return null;
  const title = documentTitle(record.document);
  return (
    <button
      type="button"
      className="record-cover"
      onClick={() => onOpen(cover)}
      aria-label={`Open the cover of ${title}`}
    >
      <ArtworkImage id={cover} variant="full" eager alt={`Cover of ${title}`} />
    </button>
  );
}

/** A person's portrait or a studio's logo in the record header. */
export function RecordPortrait({ record }: { record: RecordView }) {
  const field = imageFieldsOf(record.type).find((spec) => spec.kind === 'image');
  const id = field ? singleImageOf(record.document, field.name) : null;
  const [open, setOpen] = useState(false);
  if (!field || !id) return null;
  const title = documentTitle(record.document);
  const alt = `${field.label} of ${title}`;
  return (
    <>
      <button
        type="button"
        className={`record-portrait record-portrait-${field.name}`}
        onClick={() => setOpen(true)}
        aria-label={`Open the ${field.label.toLowerCase()} of ${title}`}
      >
        <ArtworkImage id={id} variant="thumbnail" eager alt={alt} ratio={field.ratio} />
      </button>
      <ImageViewer
        images={[id]}
        index={open ? 0 : null}
        field={field}
        title={field.label}
        recordTitle={title}
        onIndex={() => undefined}
        onClose={() => setOpen(false)}
      />
    </>
  );
}

/** The gallery section of a video page: thumbnails in order, each opening the viewer. */
export function VideoGallery({ record, viewer }: { record: RecordView; viewer: GalleryViewer }) {
  const field = imageFieldsOf('video').find((spec) => spec.kind === 'imageList');
  const { images, index, setIndex } = viewer;
  const cover = coverOf(record.document);
  const thumbnails = useRef<(HTMLButtonElement | null)[]>([]);
  const [returnTo, setReturnTo] = useState<{ index: number } | null>(null);

  // Return to the thumbnail of the image the viewer showed last, after the dialog has put focus back.
  useEffect(() => {
    if (returnTo) thumbnails.current[returnTo.index]?.focus();
  }, [returnTo]);

  if (!field || images.length === 0) return null;
  return (
    <section className="record-section" aria-labelledby="gallery-heading">
      <h2 id="gallery-heading">Gallery ({images.length})</h2>
      <ul className="record-gallery">
        {images.map((id, position) => (
          <li key={id}>
            <button
              type="button"
              ref={(element) => {
                thumbnails.current[position] = element;
              }}
              className="record-gallery-thumb"
              onClick={() => viewer.openThumbnail(position)}
              aria-label={`Open image ${(position + 1).toString()} of ${images.length.toString()}${id === cover ? ', the cover' : ''}`}
            >
              <ArtworkImage id={id} ratio={field.ratio} />
              {id === cover && (
                <span className="record-gallery-cover">
                  <Badge tone="accent">Cover</Badge>
                </span>
              )}
            </button>
          </li>
        ))}
      </ul>
      <ImageViewer
        images={images}
        index={index}
        field={field}
        title="Gallery"
        recordTitle={documentTitle(record.document)}
        cover={cover}
        onIndex={setIndex}
        onClose={() => {
          if (viewer.fromThumbnail && index !== null) setReturnTo({ index });
          setIndex(null);
        }}
      />
    </section>
  );
}

const SWIPE_DISTANCE = 40;

/**
 * A larger view of one image with arrow and close icons, its position, and whether it is the cover. Arrow keys move
 * through the images, Escape closes, and a horizontal swipe moves on touch screens.
 */
export function ImageViewer({
  images,
  index,
  field,
  title,
  recordTitle,
  cover = null,
  onIndex,
  onClose,
}: {
  images: readonly string[];
  index: number | null;
  field: ImageFieldSpec | undefined;
  title: string;
  /** The record's title; with it the viewer offers Report image. */
  recordTitle?: string;
  cover?: string | null;
  onIndex: (index: number) => void;
  onClose: () => void;
}) {
  const open = index !== null && index >= 0 && index < images.length;
  const count = images.length;
  const touchStart = useRef<number | null>(null);

  useEffect(() => {
    if (!open || count < 2) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'ArrowLeft' && index > 0) {
        event.preventDefault();
        onIndex(index - 1);
      } else if (event.key === 'ArrowRight' && index < count - 1) {
        event.preventDefault();
        onIndex(index + 1);
      }
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [open, index, count, onIndex]);

  if (!open) return null;
  const id = images[index] ?? '';
  const position = `${(index + 1).toString()} of ${count.toString()}`;
  const onTouchStart = (event: TouchEvent) => {
    touchStart.current = event.touches[0]?.clientX ?? null;
  };
  const onTouchEnd = (event: TouchEvent) => {
    const start = touchStart.current;
    const end = event.changedTouches[0]?.clientX;
    touchStart.current = null;
    if (start === null || end === undefined) return;
    if (start - end > SWIPE_DISTANCE && index < count - 1) onIndex(index + 1);
    else if (end - start > SWIPE_DISTANCE && index > 0) onIndex(index - 1);
  };

  return (
    <Dialog
      open
      onClose={onClose}
      size="large"
      className="image-viewer"
      title={
        <span className="image-viewer-title">
          {count > 1 ? `${title}: image ${position}` : title}
          {id === cover && <Badge tone="accent">Cover</Badge>}
        </span>
      }
    >
      <div className="image-viewer-stage" onTouchStart={onTouchStart} onTouchEnd={onTouchEnd}>
        {count > 1 && (
          <IconButton
            label="Previous image"
            icon={<ChevronLeft />}
            className="image-viewer-nav image-viewer-prev"
            disabled={index === 0}
            onClick={() => onIndex(index - 1)}
          />
        )}
        <ArtworkImage
          key={id}
          id={id}
          variant="full"
          eager
          ratio={field?.ratio ?? 16 / 9}
          alt={count > 1 ? `Image ${position}` : title}
          className="image-viewer-image"
        />
        {count > 1 && (
          <IconButton
            label="Next image"
            icon={<ChevronRight />}
            className="image-viewer-nav image-viewer-next"
            disabled={index === count - 1}
            onClick={() => onIndex(index + 1)}
            tooltip="end"
          />
        )}
      </div>
      {recordTitle && (
        <div className="image-viewer-actions">
          <ReportImageButton
            imageId={id}
            title={recordTitle}
            label={
              id === cover
                ? 'The cover'
                : count > 1
                  ? `Gallery image ${position}`
                  : `The ${(field?.label ?? 'image').toLowerCase()}`
            }
          />
        </div>
      )}
    </Dialog>
  );
}
