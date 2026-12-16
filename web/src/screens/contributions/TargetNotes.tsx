import { MessageSquare } from 'lucide-react';
import type { SubmissionComment } from '../../api';
import { formatDateTime } from '../../lib/format';
import { fieldLabel } from '../../lib/records';
import { useFieldNotes } from './notePlacement';
import './CommentThread.css';
import { MemberName } from '../../components';

interface TargetNotesProps {
  comments: readonly SubmissionComment[];
  /** The latest revision, so comments on an earlier one say so. */
  currentRevision: number;
  /** Whether the contributor reads the notes; their own comments then read “You”. */
  asAuthor?: boolean;
  /** Name the field and item, for notes shown with their record instead of beside the field. */
  describeTarget?: boolean;
  /** Names an item of a collection, for example a linked record by its name. */
  itemLabel?: (field: string, item: string) => string;
}

/** Comments shown beside the record, field, or item they are about, each with its author and revision. */
export function TargetNotes({
  comments,
  currentRevision,
  asAuthor = false,
  describeTarget = false,
  itemLabel = (_field, item) => item,
}: TargetNotesProps) {
  if (comments.length === 0) return null;
  return (
    <ul className="target-notes" aria-label="Comments on this">
      {comments.map((comment) => {
        const target = comment.target;
        return (
          <li key={comment.id} className="target-note">
            <MessageSquare aria-hidden="true" className="inline-icon" />{' '}
            <span className="text-meta">
              {asAuthor && comment.byContributor ? 'You' : <MemberName member={comment.author} />} ·{' '}
              <time dateTime={comment.createdAt}>{formatDateTime(comment.createdAt)}</time> ·
              Revision {comment.revision}
              {comment.revision < currentRevision && ' (earlier)'}
              {describeTarget && target?.field && ` · ${fieldLabel(target.field)}`}
              {target?.field && target.item && ` · ${itemLabel(target.field, target.item)}`}
            </span>{' '}
            <span className="target-note-body">{comment.body}</span>
          </li>
        );
      })}
    </ul>
  );
}

/** In the contributor's editor: the comments on one field of a record, with every item comment of that field. */
export function FieldNotes({ recordRef, field }: { recordRef: string; field: string }) {
  const data = useFieldNotes();
  if (!data) return null;
  const list = data.comments.filter(
    (comment) => comment.target?.ref === recordRef && comment.target.field === field,
  );
  return (
    <TargetNotes
      comments={list}
      currentRevision={data.currentRevision}
      asAuthor
      itemLabel={data.itemLabel}
    />
  );
}

/** In the contributor's editor: comments on the whole record and on fields without a control of their own. */
export function RecordNotes({
  recordRef,
  shownFields,
}: {
  recordRef: string;
  shownFields: readonly string[];
}) {
  const data = useFieldNotes();
  if (!data) return null;
  const list = data.comments.filter(
    (comment) =>
      comment.target?.ref === recordRef &&
      (!comment.target.field || !shownFields.includes(comment.target.field)),
  );
  return (
    <TargetNotes
      comments={list}
      currentRevision={data.currentRevision}
      asAuthor
      describeTarget
      itemLabel={data.itemLabel}
    />
  );
}
