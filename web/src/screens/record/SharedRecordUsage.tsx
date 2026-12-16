import { Link } from 'react-router';
import { useVideoList, type RecordType } from '../../api';
import { formatCount } from '../../lib/format';
import { typeLabel } from '../../lib/records';
import { FACETS, browsePath } from '../browse/filters';

interface SharedRecordUsageProps {
  type: RecordType;
  id: string;
  /** The sentence that follows the count, for example what happens once the change is published. */
  consequence?: string;
}

/**
 * How many published videos link a person, studio, classification, or source, with a link to the
 * list (vision: shared edits). Shown before submission in the editor and during review, so the
 * author and the reviewer know how far a change to the shared record reaches. The count is the
 * catalog's own filtered list of direct links, so it covers what the member may see. The list opens
 * in a new tab, so open work in the editor stays in place.
 */
export function SharedRecordUsage({
  type,
  id,
  consequence = 'A change to it applies to all of them.',
}: SharedRecordUsageProps) {
  const facet = FACETS.find((candidate) => candidate.type === type);
  const filters = facet ? { [facet.key]: id } : {};
  const videos = useVideoList(
    { page: 1, pageSize: 25, sort: 'releaseDate', filters },
    facet !== undefined,
  );
  if (!facet) return null;
  const singular = typeLabel(type).toLowerCase();

  if (videos.isPending) {
    return (
      <p className="shared-usage text-meta" role="status">
        Counting the published videos that use this {singular}…
      </p>
    );
  }
  if (videos.isError) {
    return (
      <p className="shared-usage text-meta" role="status">
        The published videos that use this {singular} could not be counted.{' '}
        <Link to={browsePath('videos', filters)} target="_blank" rel="noreferrer">
          Show the videos
        </Link>
      </p>
    );
  }
  const total = videos.data.total;
  if (total === 0) {
    return (
      <p className="shared-usage text-secondary" role="status">
        No published video uses this {singular} yet.
      </p>
    );
  }
  return (
    <p className="shared-usage text-secondary" role="status">
      Used by <strong>{formatCount(total, 'published video')}</strong>. {consequence}{' '}
      <Link to={browsePath('videos', filters)} target="_blank" rel="noreferrer">
        Show the {total === 1 ? 'video' : 'videos'}
      </Link>
    </p>
  );
}
