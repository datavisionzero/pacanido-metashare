import { useState } from 'react';
import type { RecordView } from '../../api';
import { galleryOf } from '../../lib/artwork';

/** The state of the gallery viewer, shared by the cover and the gallery section of a video page. */
export function useGalleryViewer(record: RecordView) {
  const images = galleryOf(record.document);
  const [index, setIndex] = useState<number | null>(null);
  // Whether the viewer was opened from a gallery thumbnail, which gets the focus back on close.
  const [fromThumbnail, setFromThumbnail] = useState(false);
  return {
    images,
    index,
    setIndex,
    fromThumbnail,
    openThumbnail: (position: number) => {
      setFromThumbnail(true);
      setIndex(position);
    },
    openImage: (id: string) => {
      const position = images.indexOf(id);
      setFromThumbnail(false);
      setIndex(position >= 0 ? position : 0);
    },
  };
}

export type GalleryViewer = ReturnType<typeof useGalleryViewer>;
