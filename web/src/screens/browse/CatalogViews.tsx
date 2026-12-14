import { Link } from 'react-router';
import { Layers } from 'lucide-react';
import type { NamedSummary, VideoSummary } from '../../api';
import { RecordCard, RecordGrid, Table, type Column } from '../../components';
import { formatCalendarDate, formatCount } from '../../lib/format';
import { recordPath, type CollectionInfo } from '../../lib/records';

/** Where "Back to results" on the record page returns to. */
export interface ReturnState {
  from: string;
}

function StudioLinks({ video }: { video: VideoSummary }) {
  if (video.studios.length === 0) return <span className="text-muted">—</span>;
  return (
    <>
      {video.studios.map((studio, index) => (
        <span key={studio.id}>
          {index > 0 && ', '}
          <Link to={recordPath('studio', studio.id)} className="quiet-link">
            {studio.name}
          </Link>
        </span>
      ))}
    </>
  );
}

/** The compact video table used while artwork is disabled: title first, then context. */
export function VideoTable({
  videos,
  from,
  caption = 'Videos',
}: {
  videos: readonly VideoSummary[];
  from: string;
  caption?: string;
}) {
  const columns: Column<VideoSummary>[] = [
    {
      key: 'title',
      header: 'Title',
      rowHeader: true,
      render: (video) => (
        <>
          <Link
            to={recordPath('video', video.id)}
            state={{ from } satisfies ReturnState}
            className="record-link"
          >
            {video.title}
          </Link>
          {video.studios.length > 0 && (
            <span className="cell-phone-only text-meta">
              {video.studios.map((studio) => studio.name).join(', ')}
            </span>
          )}
        </>
      ),
    },
    {
      key: 'released',
      header: 'Released',
      render: (video) => formatCalendarDate(video.publishedOn),
    },
    // Videos link studios only once the profile has studio fields; hide the column until a row has one.
    ...(videos.some((video) => video.studios.length > 0)
      ? [
          {
            key: 'studio',
            header: 'Studio',
            hideOnPhone: true,
            render: (video: VideoSummary) => <StudioLinks video={video} />,
          },
        ]
      : []),
    {
      key: 'versions',
      header: 'Versions',
      align: 'end',
      render: (video) => (
        <span aria-label={formatCount(video.versionCount, 'file version')}>
          {video.versionCount}
        </span>
      ),
    },
  ];
  return <Table caption={caption} columns={columns} rows={videos} rowKey={(video) => video.id} />;
}

/** The image grid for videos, used when artwork is enabled. Missing images keep the title link. */
export function VideoGrid({ videos, from }: { videos: readonly VideoSummary[]; from: string }) {
  return (
    <RecordGrid>
      {videos.map((video) => (
        <RecordCard
          key={video.id}
          to={recordPath('video', video.id)}
          state={{ from } satisfies ReturnState}
          title={video.title}
          imageUrl={null}
          meta={[
            video.studios.map((studio) => studio.name).join(', '),
            video.publishedOn ? formatCalendarDate(video.publishedOn) : null,
          ]}
          count={{
            value: video.versionCount,
            label: formatCount(video.versionCount, 'file version'),
            icon: <Layers aria-hidden="true" />,
          }}
        />
      ))}
    </RecordGrid>
  );
}

/** People, studios, and classification types as a compact list of names. */
export function NamedTable({
  collection,
  items,
  from,
}: {
  collection: CollectionInfo;
  items: readonly NamedSummary[];
  from: string;
}) {
  const columns: Column<NamedSummary>[] = [
    {
      key: 'name',
      header: 'Name',
      rowHeader: true,
      render: (item) => (
        <Link
          to={recordPath(collection.type, item.id)}
          state={{ from } satisfies ReturnState}
          className="record-link"
        >
          {item.name}
        </Link>
      ),
    },
  ];
  return (
    <Table caption={collection.label} columns={columns} rows={items} rowKey={(item) => item.id} />
  );
}
