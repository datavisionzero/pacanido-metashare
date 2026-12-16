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
  /** Whether to name the item; notes shown inside the item itself leave it out. */
  nameItem?: boolean;
}

/** Comments shown beside the record, field, or item they are about, each with its author and revision. */
export function TargetNotes({
  comments,
  currentRevision,
  asAuthor = false,
  describeTarget = false,
  itemLabel = (_field, item) => item,
  nameItem = true,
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
              {nameItem &&
                target?.field &&
                target.item &&
                ` · ${itemLabel(target.field, target.item)}`}
            </span>{' '}
            <span className="target-note-body">{comment.body}</span>
          </li>
        );
      })}
    </ul>
  );
}

/** Whether a comment names one of the fields. */
function onFields(comment: SubmissionComment, recordRef: string, fields: readonly string[]) {
  const target = comment.target;
  return target?.ref === recordRef && !!target.field && fields.includes(target.field);
}

/**
 * In the contributor's editor: the comments on one field of a record, or on several fields one control shows. An item
 * comment stays here unless `placed` says the control shows it beside its item, as `ItemNotes`.
 */
export function FieldNotes({
  recordRef,
  field,
  placed,
}: {
  recordRef: string;
  field: string | readonly string[];
  placed?: (field: string, item: string) => boolean;
}) {
  const data = useFieldNotes();
  if (!data) return null;
  const fields = typeof field === 'string' ? [field] : field;
  const list = data.comments.filter(
    (comment) =>
      onFields(comment, recordRef, fields) &&
      !(
        comment.target?.field &&
        comment.target.item &&
        placed?.(comment.target.field, comment.target.item)
      ),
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

/**
 * In the contributor's editor: the comments on one item, such as a gallery image, a linked record, a credit, or a file
 * version, shown inside the control that displays it (vision: "The web editor shows each targeted comment beside the
 * relevant item").
 */
export function ItemNotes({
  recordRef,
  field,
  matches,
}: {
  recordRef: string;
  field: string | readonly string[];
  matches: (item: string, field: string) => boolean;
}) {
  const data = useFieldNotes();
  if (!data) return null;
  const fields = typeof field === 'string' ? [field] : field;
  const list = data.comments.filter(
    (comment) =>
      onFields(comment, recordRef, fields) &&
      !!comment.target?.field &&
      !!comment.target.item &&
      matches(comment.target.item, comment.target.field),
  );
  return (
    <TargetNotes comments={list} currentRevision={data.currentRevision} asAuthor nameItem={false} />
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
