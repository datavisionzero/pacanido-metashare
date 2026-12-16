import { Link } from 'react-router';
import { useRecordReach, useVideoList, type RecordType } from '../../api';
import { formatCount } from '../../lib/format';
import { typeLabel } from '../../lib/records';
import { browsePath, reachFilters } from '../browse/filters';

interface SharedRecordUsageProps {
  type: RecordType;
  id: string;
  /** The sentence that follows the count, for example what happens once the change is published. */
  consequence?: string;
  /** For reviewers: also count the videos members cannot see, which the list leaves out. */
  reviewer?: boolean;
}

/**
 * How many published videos link a person, studio, classification, or source, with a link to the
 * list (vision: shared edits). Shown before submission in the editor and during review, so the
 * author and the reviewer know how far a change to the shared record reaches. The reach covers
 * direct links and the videos whose complete response includes the record as the owner of a linked
 * studio or the parent of a linked category. The count is the catalog's own filtered list, so it
 * covers what the member may see; a reviewer also learns how many withheld videos it reaches, which
 * the list cannot show. The list opens in a new tab, so open work in the editor stays in place.
 */
export function SharedRecordUsage({
  type,
  id,
  consequence = 'A change to it applies to all of them.',
  reviewer = false,
}: SharedRecordUsageProps) {
  const filters = reachFilters(type, id);
  const shared = Object.keys(filters).length > 0;
  const videos = useVideoList({ page: 1, pageSize: 25, sort: 'releaseDate', filters }, shared);
  const reach = useRecordReach(id, shared && reviewer);
  if (!shared) return null;
  const singular = typeLabel(type).toLowerCase();

  // A reviewer's count waits for the reach; if it cannot be read, the count of the list still stands.
  if (videos.isPending || (reviewer && reach.isPending)) {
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
  const listed = videos.data.total;
  // A reviewer's count includes withheld videos; the list still shows only what members see.
  const notListed = reviewer && reach.data ? reach.data.notListed : 0;
  const total = listed + notListed;
  const hidden =
    notListed > 0
      ? ` ${formatCount(notListed, 'of them is', 'of them are')} withheld from members, so the list leaves ${notListed === 1 ? 'it' : 'them'} out.`
      : '';
  if (total === 0) {
    return (
      <p className="shared-usage text-secondary" role="status">
        No published video uses this {singular} yet.
      </p>
    );
  }
  return (
    <p className="shared-usage text-secondary" role="status">
      Used by <strong>{formatCount(total, 'published video')}</strong>. {consequence}
      {hidden}{' '}
      {listed > 0 && (
        <Link to={browsePath('videos', filters)} target="_blank" rel="noreferrer">
          Show the {listed === 1 ? 'video' : 'videos'}
        </Link>
      )}
    </p>
  );
}
