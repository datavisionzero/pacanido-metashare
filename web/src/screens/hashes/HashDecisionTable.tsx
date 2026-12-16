import { Link } from 'react-router';
import type { HashDecisionEntry, VideoRef } from '../../api';
import { Badge, CopyValue, MemberName, Table, type Column } from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { recordPath } from '../../lib/records';
import { HASH_DECISION_LABEL } from './hashLabels';

// The history of hash decisions, shared by Review → Hash history and the decision screen of one match.

function VideoLink({ video }: { video: VideoRef }) {
  if (video.state !== 'published') {
    return (
      <span>
        {video.title} <Badge>Archived</Badge>
      </span>
    );
  }
  return <Link to={recordPath('video', video.id)}>{video.title}</Link>;
}

function DecidedBy({ entry }: { entry: HashDecisionEntry }) {
  if (entry.by) return <MemberName member={entry.by} />;
  return <span>{entry.kind === 'released' ? 'Archive retention' : 'A former member'}</span>;
}

export function HashDecisionTable({
  caption,
  items,
  showHash = true,
}: {
  caption: string;
  items: readonly HashDecisionEntry[];
  /** The decision screen of one match already names its OSHash. */
  showHash?: boolean;
}) {
  const columns: Column<HashDecisionEntry>[] = [
    {
      key: 'when',
      header: 'When',
      rowHeader: true,
      render: (entry) => <span className="text-meta">{formatDateTime(entry.at)}</span>,
    },
    {
      key: 'decision',
      header: 'Decision',
      render: (entry) => {
        const spec = HASH_DECISION_LABEL[entry.kind];
        return (
          <span className="queue-deadline">
            <Badge tone={spec.tone}>{spec.label}</Badge>
            {entry.resolvedReports > 0 && (
              <span className="text-meta">
                {formatCount(entry.resolvedReports, 'report or claim', 'reports or claims')} closed
              </span>
            )}
          </span>
        );
      },
    },
    ...(showHash
      ? [
          {
            key: 'hash',
            header: 'OSHash',
            render: (entry: HashDecisionEntry) => <CopyValue value={entry.oshash} label="OSHash" />,
          },
        ]
      : []),
    {
      key: 'video',
      header: 'Video',
      render: (entry) =>
        entry.video ? (
          <span className="queue-deadline">
            <VideoLink video={entry.video} />
            {entry.targetVideo && (
              <span className="text-meta">
                Moved to <VideoLink video={entry.targetVideo} />
              </span>
            )}
          </span>
        ) : (
          <span className="text-meta">No video</span>
        ),
    },
    {
      key: 'by',
      header: 'By',
      hideOnPhone: true,
      render: (entry) => <DecidedBy entry={entry} />,
    },
    {
      key: 'reason',
      header: 'Reason',
      render: (entry) =>
        entry.reason ? (
          <span className="cell-reason">{entry.reason}</span>
        ) : (
          <span className="text-meta">No reason recorded</span>
        ),
    },
  ];
  return (
    <Table
      caption={caption}
      columns={columns}
      rows={items}
      rowKey={(entry) => `${entry.kind}-${entry.at}-${entry.associationId ?? entry.oshash}`}
    />
  );
}
