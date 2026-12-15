import { useState, type CSSProperties } from 'react';
import { ImageOff } from 'lucide-react';
import { imagePaths } from '../api/images';
import './ArtworkImage.css';

export interface ArtworkImageProps {
  /** The image use ID. Every image comes from the application after its authorization check. */
  id: string;
  /** `thumbnail` loads the 400 px version; profile pictures have none and use `full`. */
  variant?: 'thumbnail' | 'full';
  /** Describes the image. Leave empty when a visible caption or title already names it. */
  alt?: string;
  /** The box's width divided by its height. The box keeps this shape while loading, so the layout never moves. */
  ratio?: number;
  /** Loads at once instead of when the image approaches the viewport, for the page's main image. */
  eager?: boolean;
  className?: string;
  /** How the image fills the box: `contain` shows all of it, `cover` fills the box for small round avatars. */
  fit?: 'contain' | 'cover';
}

/**
 * A catalog image or profile picture in a box of fixed shape. It loads lazily and shows a neutral placeholder,
 * never a broken image icon, when the image is missing, hidden, or cannot be loaded.
 */
export function ArtworkImage({
  id,
  variant = 'thumbnail',
  alt = '',
  ratio = 16 / 9,
  eager = false,
  className,
  fit = 'contain',
}: ArtworkImageProps) {
  const src = variant === 'thumbnail' ? imagePaths.thumbnail(id) : imagePaths.image(id);
  const [state, setState] = useState<{ src: string; status: 'loading' | 'loaded' | 'failed' }>({
    src,
    status: 'loading',
  });
  const status = state.src === src ? state.status : 'loading';
  const style = { '--artwork-ratio': ratio.toString() } as CSSProperties;
  return (
    <span
      className={['artwork', `artwork-${fit}`, `artwork-${status}`, className]
        .filter(Boolean)
        .join(' ')}
      style={style}
    >
      {status === 'failed' ? (
        <ImagePlaceholder label={alt ? `${alt} is not available` : 'Image not available'} />
      ) : (
        <img
          src={src}
          alt={alt}
          loading={eager ? 'eager' : 'lazy'}
          decoding="async"
          draggable={false}
          onLoad={() => setState({ src, status: 'loaded' })}
          onError={() => setState({ src, status: 'failed' })}
        />
      )}
    </span>
  );
}

/** The neutral stand-in for a missing image. */
export function ImagePlaceholder({ label }: { label?: string }) {
  return (
    <span className="artwork-placeholder" role={label ? 'img' : undefined} aria-label={label}>
      <ImageOff aria-hidden="true" />
    </span>
  );
}
