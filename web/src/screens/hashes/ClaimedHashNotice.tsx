import type { ReactNode } from 'react';
import { Link } from 'react-router';
import { useRecord, type FileVersion } from '../../api';
import { Button, Notice } from '../../components';
import { documentTitle, recordPath } from '../../lib/records';
import { ownReportPath } from './hashPaths';

/**
 * A claim of an OSHash that belongs to another video (decision record 0032): the server flagged it for reviewers and
 * named the holding match, unless that video is hidden from members. The same notice serves the add-version dialog and
 * a proposal's preview.
 */
export interface Claimed {
  reportId: string;
  /** The video and version that hold the hash; absent when that video is hidden from members. */
  videoId: string | null;
  versionId: string | null;
}

/** The match that holds a claimed OSHash, ready to report. */
export interface Holder {
  videoId: string;
  title: string;
  version: FileVersion;
}

/**
 * The OSHash belongs to another video. The published match stays, the server flagged this claim for
 * reviewers, and the member learns which video holds the hash and can report that match.
 */
export function ClaimedElsewhere({
  claimed,
  title,
  outcome,
  onReport,
}: {
  claimed: Claimed;
  title: string;
  /** What happened to the member's change, for example "Nothing was added." */
  outcome: string;
  onReport: (holder: Holder) => void;
}) {
  const follow = <Link to={ownReportPath(claimed.reportId)}>Follow your claim</Link>;
  if (!claimed.videoId || !claimed.versionId) {
    return (
      <Notice tone="warning" title="This OSHash belongs to another video">
        {outcome} The published match stays unchanged, and reviewers were told about your claim.{' '}
        {follow}
      </Notice>
    );
  }
  return (
    <HolderNotice
      videoId={claimed.videoId}
      versionId={claimed.versionId}
      follow={follow}
      title={title}
      outcome={outcome}
      onReport={onReport}
    />
  );
}

function HolderNotice({
  videoId,
  versionId,
  follow,
  title,
  outcome,
  onReport,
}: {
  videoId: string;
  versionId: string;
  follow: ReactNode;
  title: string;
  outcome: string;
  onReport: (holder: Holder) => void;
}) {
  const holder = useRecord(videoId);
  const holderTitle = holder.data ? documentTitle(holder.data.document) : null;
  const version = holder.data?.versions?.find((entry) => entry.id === versionId) ?? null;
  return (
    <Notice
      tone="warning"
      title="This OSHash belongs to another video"
      actions={
        version &&
        holderTitle && (
          <Button
            variant="secondary"
            size="small"
            onClick={() => onReport({ videoId, title: holderTitle, version })}
          >
            Report the match
          </Button>
        )
      }
    >
      <p>
        It is a file version of{' '}
        <Link to={recordPath('video', videoId)}>{holderTitle ?? 'another video'}</Link>
        {version?.label ? ` (${version.label})` : ''}. {outcome} The published match stays
        unchanged, and reviewers were told about your claim.
      </p>
      <p>
        If the file belongs to <strong>{title}</strong>, report the match and explain why. {follow}
      </p>
    </Notice>
  );
}
