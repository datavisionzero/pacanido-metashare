import type { ReactNode } from 'react';
import { ArtworkImage, Badge } from '../../components';
import { imageField } from '../../lib/artwork';
import './ImageComparison.css';

function idsOf(value: unknown): string[] {
  if (typeof value === 'string' && value) return [value];
  if (Array.isArray(value))
    return value.filter((entry): entry is string => typeof entry === 'string' && entry !== '');
  return [];
}

/**
 * Shows the images of an artwork field in a comparison, so the published and proposed images sit side by side.
 * Images that the other side lacks are marked as added or removed. Notes on one image, such as a reviewer's comment,
 * appear under it: on the proposed side, or on the published side for an image the proposal removes. Other fields
 * return null and keep their text.
 */
export function renderImageValue(
  field: string,
  value: unknown,
  side: 'before' | 'after',
  other: unknown,
  renderNote?: (item: string) => ReactNode,
): ReactNode | null {
  const spec = imageField(field);
  if (!spec) return null;
  const ids = idsOf(value);
  if (ids.length === 0) return <span className="text-muted">—</span>;
  const others = idsOf(other);
  const ordered = spec.kind === 'imageList';
  return (
    <ul
      className="image-compare"
      aria-label={`${spec.label}, ${side === 'before' ? 'published' : 'proposed'}`}
    >
      {ids.map((id, index) => {
        const changed = !others.includes(id);
        const position = ordered ? `Image ${(index + 1).toString()}` : spec.label;
        return (
          <li
            key={id}
            className={[
              'image-compare-item',
              changed && (side === 'after' ? 'image-compare-added' : 'image-compare-removed'),
            ]
              .filter(Boolean)
              .join(' ')}
          >
            <ArtworkImage id={id} ratio={spec.ratio} alt={position} />
            <span className="image-compare-caption">
              {ordered && <span className="text-meta">{index + 1}</span>}
              {changed &&
                (side === 'after' ? (
                  <Badge tone="success">Added</Badge>
                ) : (
                  <Badge tone="danger">Removed</Badge>
                ))}
            </span>
            {(side === 'after' || changed) && renderNote?.(id)}
          </li>
        );
      })}
    </ul>
  );
}
