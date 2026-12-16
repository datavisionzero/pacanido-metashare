import { useState, type SubmitEvent } from 'react';
import { Lock, MessageSquare, Reply } from 'lucide-react';
import {
  isApiError,
  useAddComment,
  useComments,
  type CommentTarget,
  type ProposalItem,
  type SubmissionComment,
  type SubmissionRecord,
} from '../../api';
import {
  Badge,
  Button,
  LoadingState,
  Notice,
  Select,
  TextArea,
  MemberName,
  creditedName,
} from '../../components';
import { formatDateTime } from '../../lib/format';
import { fieldLabel } from '../../lib/records';
import { threadEntries } from './commentThreadData';
import { commentFields, commentItems } from './commentTargets';
import { describeItem, type NameLookup } from './values';
import './CommentThread.css';

interface CommentThreadProps {
  submissionId: string;
  /** Whether a Moderator or Administrator reads the thread; otherwise its author does. */
  asReviewer: boolean;
  currentRevision: number;
  /** The affected records, to name the record a targeted comment refers to. */
  records: readonly SubmissionRecord[];
  /** Whether new comments and replies can be written. Closed work stays readable. */
  canWrite: boolean;
  headingId?: string;
  /**
   * The changed fields per record reference. When given, a new comment can name the record and field it is about, so
   * the comment stays tied to that place in the revision it was written on.
   */
  changedFields?: Readonly<Record<string, readonly string[]>>;
  /**
   * The records of the current revision. With them a comment can also name any other field the record has a value for
   * and one item of a collection, such as an image, a credit, or a linked record.
   */
  items?: readonly ProposalItem[];
  /** Names linked records, so item targets read as names. */
  nameOf?: NameLookup;
}

const KIND_BADGES: Record<string, { label: string; tone: 'warning' | 'neutral' }> = {
  changes_requested: { label: 'Changes requested', tone: 'warning' },
  closure: { label: 'Closed', tone: 'neutral' },
};

/**
 * The private feedback thread of a submission: general comments, comments on a record or field, and replies. Each
 * comment names the revision it was written on, so feedback on an earlier revision never seems to describe a later
 * one. Only the author, Moderators, and Administrators see it.
 */
export function CommentThread({
  submissionId,
  asReviewer,
  currentRevision,
  records,
  canWrite,
  headingId = 'comments-heading',
  changedFields,
  items,
  nameOf = () => null,
}: CommentThreadProps) {
  const comments = useComments(submissionId, asReviewer);
  const [replyTo, setReplyTo] = useState<string | null>(null);

  const recordTitle = (ref: string) => records.find((record) => record.ref === ref)?.title || ref;

  const authorName = (comment: SubmissionComment) => {
    if (!asReviewer && comment.byContributor) return 'You';
    return creditedName(comment.author);
  };

  const renderComment = (comment: SubmissionComment, isReply: boolean) => {
    const badge = KIND_BADGES[comment.kind];
    return (
      <article
        className={isReply ? 'comment comment-reply' : 'comment'}
        aria-label={`Comment by ${authorName(comment)}`}
      >
        <header className="comment-meta">
          {!asReviewer && comment.byContributor ? (
            <strong>{authorName(comment)}</strong>
          ) : (
            <MemberName member={comment.author} strong />
          )}
          {asReviewer && comment.byContributor && <span className="text-meta">Contributor</span>}
          {badge && <Badge tone={badge.tone}>{badge.label}</Badge>}
          <span className="text-meta">
            <time dateTime={comment.createdAt}>{formatDateTime(comment.createdAt)}</time> · Revision{' '}
            {comment.revision}
            {comment.revision < currentRevision && ' (earlier)'}
          </span>
        </header>
        {comment.target && (
          <p className="comment-target text-meta">
            On {recordTitle(comment.target.ref)}
            {comment.target.field && ` · ${fieldLabel(comment.target.field)}`}
            {comment.target.item &&
              ` · ${describeItem(comment.target.field, comment.target.item, nameOf)}`}
          </p>
        )}
        <p className="comment-body">{comment.body}</p>
      </article>
    );
  };

  return (
    <section className="stack comment-thread" aria-labelledby={headingId}>
      <h2 id={headingId}>{asReviewer ? 'Comments with the author' : 'Feedback and comments'}</h2>
      <p className="text-meta">
        <Lock aria-hidden="true" className="inline-icon" />{' '}
        {asReviewer
          ? 'Only the contributor, Moderators, and Administrators can read these comments.'
          : 'Only you, Moderators, and Administrators can read these comments.'}
      </p>
      {comments.isPending ? (
        <LoadingState label="Loading comments" rows={2} />
      ) : comments.isError ? (
        <Notice tone="warning">
          The comments could not be loaded.{' '}
          <button type="button" className="link-button" onClick={() => void comments.refetch()}>
            Try again
          </button>
        </Notice>
      ) : comments.data.items.length === 0 ? (
        <p className="text-secondary">
          <MessageSquare aria-hidden="true" className="inline-icon" /> No comments yet.
          {asReviewer && ' Comments never change the timer or the decision.'}
        </p>
      ) : (
        <ol className="comment-list">
          {threadEntries(comments.data.items).map(({ comment, replies }) => (
            <li key={comment.id}>
              {renderComment(comment, false)}
              {replies.length > 0 && (
                <ol className="comment-replies">
                  {replies.map((reply) => (
                    <li key={reply.id}>{renderComment(reply, true)}</li>
                  ))}
                </ol>
              )}
              {canWrite &&
                (replyTo === comment.id ? (
                  <CommentForm
                    submissionId={submissionId}
                    asReviewer={asReviewer}
                    parentId={comment.id}
                    label={`Reply to ${authorName(comment)}`}
                    submitLabel="Send reply"
                    onDone={() => setReplyTo(null)}
                    onCancel={() => setReplyTo(null)}
                  />
                ) : (
                  <Button
                    variant="quiet"
                    size="small"
                    icon={<Reply />}
                    className="comment-reply-button"
                    onClick={() => setReplyTo(comment.id)}
                    aria-label={`Reply to ${authorName(comment)}`}
                  >
                    Reply
                  </Button>
                ))}
            </li>
          ))}
        </ol>
      )}
      {canWrite && (
        <CommentForm
          submissionId={submissionId}
          asReviewer={asReviewer}
          label={asReviewer ? 'Comment for the author' : 'Comment for the reviewers'}
          submitLabel="Add comment"
          targets={changedFields ? { records, changedFields, items, nameOf } : undefined}
          hint={
            asReviewer
              ? 'The author sees it. A comment leaves the timer and the decision unchanged.'
              : 'Reviewers see it. Replying is optional; you can revise without answering.'
          }
        />
      )}
    </section>
  );
}

interface CommentFormProps {
  submissionId: string;
  asReviewer: boolean;
  parentId?: string;
  label: string;
  submitLabel: string;
  hint?: string;
  onDone?: () => void;
  onCancel?: () => void;
  /** The records and changed fields a new comment can be about. */
  targets?: {
    records: readonly SubmissionRecord[];
    changedFields: Readonly<Record<string, readonly string[]>>;
    items?: readonly ProposalItem[];
    nameOf?: NameLookup;
  };
}

const WHOLE = '';

function CommentForm({
  submissionId,
  asReviewer,
  parentId,
  label,
  submitLabel,
  hint,
  onDone,
  onCancel,
  targets,
}: CommentFormProps) {
  const add = useAddComment(submissionId, asReviewer);
  const [body, setBody] = useState('');
  const [targetRef, setTargetRef] = useState(WHOLE);
  const [targetField, setTargetField] = useState(WHOLE);
  const [targetItem, setTargetItem] = useState(WHOLE);
  const targetRecord = targets?.items?.find((item) => item.ref === targetRef);
  const fields = targetRef
    ? commentFields(targetRecord, targets?.changedFields[targetRef] ?? [])
    : [];
  const itemOptions = targetField
    ? commentItems(targetRecord, targetField, targets?.nameOf ?? (() => null))
    : [];
  const [error, setError] = useState<string | null>(null);
  const id = parentId ? `reply-${parentId}` : `comment-new-${asReviewer ? 'reviewer' : 'author'}`;

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const text = body.trim();
    if (!text) {
      setError('Write a comment.');
      document.getElementById(id)?.focus();
      return;
    }
    const target: CommentTarget | undefined = targetRef
      ? {
          ref: targetRef,
          ...(targetField ? { field: targetField } : {}),
          ...(targetField && targetItem ? { item: targetItem } : {}),
        }
      : undefined;
    add.mutate(
      { body: text, ...(parentId ? { parentId } : {}), ...(target ? { target } : {}) },
      {
        onSuccess: () => {
          setBody('');
          setError(null);
          setTargetRef(WHOLE);
          setTargetField(WHOLE);
          setTargetItem(WHOLE);
          onDone?.();
        },
        onError: (failure) => {
          const field = isApiError(failure)
            ? failure.fields.find((item) => item.field === 'body')
            : undefined;
          setError(
            field?.message ??
              (isApiError(failure) ? failure.message : 'The comment could not be sent. Try again.'),
          );
        },
      },
    );
  };

  return (
    <form
      noValidate
      className={parentId ? 'comment-form comment-form-reply' : 'comment-form'}
      onSubmit={submit}
    >
      {targets && targets.records.length > 0 && (
        <div className="comment-target-fields">
          <Select
            id={`${id}-record`}
            label="About"
            value={targetRef}
            options={[
              { value: WHOLE, label: 'The whole submission' },
              ...targets.records.map((record) => ({
                value: record.ref,
                label: record.title || record.ref,
              })),
            ]}
            onChange={(event) => {
              setTargetRef(event.target.value);
              setTargetField(WHOLE);
              setTargetItem(WHOLE);
            }}
          />
          {fields.length > 0 && (
            <Select
              id={`${id}-field`}
              label="Field"
              value={targetField}
              options={[
                { value: WHOLE, label: 'The whole record' },
                ...fields.map((field) => ({ value: field, label: fieldLabel(field) })),
              ]}
              onChange={(event) => {
                setTargetField(event.target.value);
                setTargetItem(WHOLE);
              }}
            />
          )}
          {itemOptions.length > 0 && (
            <Select
              id={`${id}-item`}
              label="Item"
              value={targetItem}
              options={[{ value: WHOLE, label: 'The whole field' }, ...itemOptions]}
              onChange={(event) => setTargetItem(event.target.value)}
            />
          )}
        </div>
      )}
      <TextArea
        id={id}
        label={label}
        hint={hint}
        rows={parentId ? 2 : 3}
        value={body}
        onChange={(event) => {
          setBody(event.target.value);
          setError(null);
        }}
        error={error ?? undefined}
        autoFocus={Boolean(parentId)}
      />
      <div className="row">
        <Button type="submit" variant="secondary" size="small" loading={add.isPending}>
          {submitLabel}
        </Button>
        {onCancel && (
          <Button variant="quiet" size="small" onClick={onCancel} disabled={add.isPending}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  );
}
