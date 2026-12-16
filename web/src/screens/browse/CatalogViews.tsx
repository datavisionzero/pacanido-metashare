import { Link } from 'react-router';
import { Building2, Layers, UserRound } from 'lucide-react';
import { useRecords, type NamedSummary, type VideoSummary } from '../../api';
import { imagePaths } from '../../api';
import { ListThumbnail, RecordCard, RecordGrid, Table, type Column } from '../../components';
import { useShare } from '../../app/useSession';
import { listImageOf } from '../../lib/artwork';
import { formatCalendarDate, formatCount } from '../../lib/format';
import { documentTitle, recordPath, type CollectionInfo } from '../../lib/records';
import { missingText } from './missing';

/** Where "Back to results" on the record page returns to. */
export interface ReturnState {
  from: string;
}

/** Set on the link back to a list, so the list restores the member's position. */
export interface RestoreState {
  restore: true;
}

/** The alternative name or title that matched a search, shown beside the primary one. */
function Matched({ name }: { name?: string | null }) {
  if (!name) return null;
  return <span className="list-matched text-meta">Matches “{name}”</span>;
}

function Missing({ fields }: { fields?: readonly string[] | null }) {
  const text = missingText(fields);
  return text ? <span className="list-missing text-meta">{text}</span> : null;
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
  const artwork = useShare().artworkEnabled;
  const columns: Column<VideoSummary>[] = [
    {
      key: 'title',
      header: 'Title',
      rowHeader: true,
      render: (video) => (
        <span className={artwork ? 'list-title-with-image' : undefined}>
          {artwork && <ListThumbnail id={video.coverImageId} />}
          <span className="list-title-text">
            <Link
              to={recordPath('video', video.id)}
              state={{ from } satisfies ReturnState}
              className="record-link"
            >
              {video.title}
            </Link>
            <Matched name={video.matchedName} />
            <Missing fields={video.missing} />
            {video.studios.length > 0 && (
              <span className="cell-phone-only text-meta">
                {video.studios.map((studio) => studio.name).join(', ')}
              </span>
            )}
          </span>
        </span>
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
  return (
    <Table
      caption={caption}
      columns={columns}
      rows={videos}
      rowKey={(video) => video.id}
      rowRecordId={(video) => video.id}
    />
  );
}

/** The image grid for videos, used when artwork is enabled. Missing images keep the title link. */
export function VideoGrid({ videos, from }: { videos: readonly VideoSummary[]; from: string }) {
  return (
    <RecordGrid>
      {videos.map((video) => (
        <RecordCard
          key={video.id}
          recordId={video.id}
          to={recordPath('video', video.id)}
          state={{ from } satisfies ReturnState}
          title={video.title}
          imageUrl={video.coverImageId ? imagePaths.thumbnail(video.coverImageId) : null}
          meta={[
            video.matchedName ? `Matches “${video.matchedName}”` : null,
            missingText(video.missing),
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
  const artwork = useShare().artworkEnabled;
  const columns: Column<NamedSummary>[] = [
    {
      key: 'name',
      header: 'Name',
      rowHeader: true,
      render: (item) => {
        const image = artwork ? listImageOf(collection.type, item) : null;
        const link = (
          <Link
            to={recordPath(collection.type, item.id)}
            state={{ from } satisfies ReturnState}
            className="record-link"
          >
            {item.name}
          </Link>
        );
        const matched = (
          <>
            <Matched name={item.matchedName} />
            <Missing fields={item.missing} />
          </>
        );
        return image ? (
          <span className="list-title-with-image">
            <ListThumbnail id={image.id} ratio={image.ratio} width={image.ratio < 1 ? 36 : 44} />
            <span className="list-title-text">
              {link}
              {matched}
            </span>
          </span>
        ) : (
          <span className="list-title-text">
            {link}
            {matched}
          </span>
        );
      },
    },
  ];
  const parentOf = useCategoryParents(collection.type === 'category' ? items : []);
  if (collection.type === 'category') {
    columns.push({
      key: 'parent',
      header: 'Parent category',
      render: (item) => {
        const parent = parentOf(item.id);
        if (parent === undefined) return null;
        if (parent === null) return <span className="text-secondary">Top level</span>;
        return (
          <Link to={recordPath('category', parent.id)} state={{ from } satisfies ReturnState}>
            {parent.name}
          </Link>
        );
      },
    });
  }
  return (
    <Table
      caption={collection.label}
      columns={columns}
      rows={items}
      rowKey={(item) => item.id}
      rowRecordId={(item) => item.id}
    />
  );
}

/** People or studios as an image grid with portraits or logos, used while artwork is enabled. */
export function NamedGrid({
  collection,
  items,
  from,
}: {
  collection: CollectionInfo;
  items: readonly NamedSummary[];
  from: string;
}) {
  const person = collection.type === 'person';
  return (
    <RecordGrid>
      {items.map((item) => {
        const image = person ? item.portraitImageId : item.logoImageId;
        return (
          <RecordCard
            key={item.id}
            recordId={item.id}
            to={recordPath(collection.type, item.id)}
            state={{ from } satisfies ReturnState}
            title={item.name}
            imageUrl={image ? imagePaths.thumbnail(image) : null}
            shape={person ? 'portrait' : 'square'}
            placeholder={
              person ? (
                <UserRound aria-hidden="true" className="record-card-placeholder" />
              ) : (
                <Building2 aria-hidden="true" className="record-card-placeholder" />
              )
            }
            meta={[
              item.matchedName ? `Matches “${item.matchedName}”` : null,
              missingText(item.missing),
            ]}
          />
        );
      })}
    </RecordGrid>
  );
}

/**
 * The parent column of the category list. The list returns names only, so the parent comes from
 * each category's record and the parent's own record for its name.
 */
function useCategoryParents(items: readonly NamedSummary[]) {
  const categories = useRecords(items.map((item) => item.id));
  const parentIds = items.flatMap((item) => {
    const parent = categories.records.get(item.id)?.document.parentId;
    return typeof parent === 'string' && parent ? [parent] : [];
  });
  const parents = useRecords(parentIds);
  return (id: string): { id: string; name: string } | null | undefined => {
    const record = categories.records.get(id);
    if (!record) return undefined;
    const parent = record.document.parentId;
    if (typeof parent !== 'string' || !parent) return null;
    const parentRecord = parents.records.get(parent);
    return { id: parent, name: parentRecord ? documentTitle(parentRecord.document) : '…' };
  };
}
