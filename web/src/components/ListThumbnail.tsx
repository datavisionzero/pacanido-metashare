import type { CSSProperties } from 'react';
import { ArtworkImage, ImagePlaceholder } from './ArtworkImage';

/**
 * A small image in a list row or link picker: a fixed box that loads lazily and shows the neutral placeholder when the
 * record has no image, so rows keep their height and never move while images arrive.
 */
export function ListThumbnail({
  id,
  ratio = 16 / 9,
  width = 64,
  round = false,
}: {
  id?: string | null;
  ratio?: number;
  width?: number;
  round?: boolean;
}) {
  const style = { width: `${width.toString()}px` } as CSSProperties;
  return (
    <span
      className={round ? 'list-thumbnail list-thumbnail-round' : 'list-thumbnail'}
      style={style}
      aria-hidden="true"
    >
      {id ? (
        <ArtworkImage key={id} id={id} ratio={ratio} fit={round ? 'cover' : 'contain'} />
      ) : (
        <span
          className="artwork list-thumbnail-empty"
          style={{ '--artwork-ratio': ratio.toString() } as CSSProperties}
        >
          <ImagePlaceholder />
        </span>
      )}
    </span>
  );
}
