import { useLocation } from 'react-router';
import { useListPreferences, useVideoList, type RecordView } from '../../api';
import { useShare } from '../../app/useSession';
import { Button, ButtonLink, Notice } from '../../components';
import { formatCount } from '../../lib/format';
import { typeLabel } from '../../lib/records';
import { VideoGrid, VideoTable } from '../browse/CatalogViews';
import { FACETS, browsePath } from '../browse/filters';

/** How many linked videos the record page shows before linking to the full, filtered list. */
const SHOWN = 12;

/**
 * The published videos that link a person, studio, or classification, by release date. The list is the catalog's
 * own filtered list, so it shows only what the member may see and "Show all" opens the same filter in Browse.
 */
export function LinkedVideos({ record }: { record: RecordView }) {
  const facet = FACETS.find((candidate) => candidate.type === record.type);
  const location = useLocation();
  const share = useShare();
  const preferences = useListPreferences();
  const filters = facet ? { [facet.key]: record.id } : {};
  const videos = useVideoList(
    { page: 1, pageSize: 25, sort: 'releaseDate', filters },
    facet !== undefined,
  );
  if (!facet) return null;

  const from = `${location.pathname}${location.search}`;
  const view =
    share.artworkEnabled && (preferences.data?.views.videos ?? 'grid') === 'grid'
      ? 'grid'
      : 'table';
  const items = videos.data?.items.slice(0, SHOWN) ?? [];
  const total = videos.data?.total ?? 0;
  const singular = typeLabel(record.type).toLowerCase();

  return (
    <section className="record-section linked-videos" aria-labelledby="linked-videos-heading">
      <div className="linked-videos-header">
        <h2 id="linked-videos-heading">Videos{videos.data ? ` (${total})` : ''}</h2>
        {total > items.length && (
          <ButtonLink to={browsePath('videos', filters)} variant="secondary" size="small">
            Show all {formatCount(total, 'video')}
          </ButtonLink>
        )}
      </div>
      {videos.isPending ? (
        <p className="text-muted">Loading videos…</p>
      ) : videos.isError ? (
        <Notice
          tone="warning"
          actions={
            <Button variant="secondary" size="small" onClick={() => void videos.refetch()}>
              Try again
            </Button>
          }
        >
          The videos could not be loaded.
        </Notice>
      ) : items.length === 0 ? (
        <p className="text-muted">No published video links this {singular} yet.</p>
      ) : view === 'grid' ? (
        <VideoGrid videos={items} from={from} />
      ) : (
        <VideoTable videos={items} from={from} caption={`Videos with this ${singular}`} />
      )}
    </section>
  );
}
