import { PageTitle } from '../../app/shell/PageTitle';
import { useRef, useState } from 'react';
import { Link, useBeforeUnload, useBlocker, useParams } from 'react-router';
import { ArrowLeft, Eye, FileQuestion, Send } from 'lucide-react';
import {
  api,
  isApiError,
  useComments,
  type ApiError,
  useReviseSubmission,
  useRevisionQuality,
  useSubmission,
  type Preview,
  type ProposalItem,
  type RecordType,
  type SubmissionDetail,
  type SubmitResult,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  ConfirmDialog,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
  creditedName,
} from '../../components';
import { formatDateTime, formatRelative } from '../../lib/format';
import { itemTitle, normalizeItems, rewriteLinks, serializeItems } from '../../lib/proposal';
import { submissionPath } from '../../lib/records';
import { primaryField } from '../../lib/recordSchema';
import { ProposalEditor } from '../editor/ProposalEditor';
import { EditorQuality } from '../editor/EditorQuality';
import { fieldId } from '../editor/fieldIds';
import { explanationProblem } from './duplicates';
import { LimitNotice } from './LimitNotice';
import { PreviewBody } from './PreviewBody';
import { SubmitSuccess } from './PreviewPage';
import { conflictId } from './conflicts';
import { FieldNotesContext, type FieldNotesData } from './notePlacement';
import { describeItem } from './values';
import { comparisonNames } from './comparisonData';
import '../editor/ProposalEditor.css';
import './Contributions.css';

/**
 * Revises an open submission through the same editor, preview, and confirmation as a new proposal.
 * The revision lives only in this page's memory until it is sent; nothing is saved as a draft.
 */
export function RevisionPage() {
  const { submissionId = '' } = useParams();
  const submission = useSubmission(submissionId);
  // Kept above the editor: sending refreshes the submission, and the new revision remounts the editor.
  const [sent, setSent] = useState<Sent | null>(null);
  useDocumentTitle('Revise submission');

  if (sent?.submissionId === submissionId) {
    return <SubmitSuccess result={sent.result} types={sent.types} />;
  }
  if (submission.isPending) return <LoadingState label="Loading the submission" />;
  if (submission.isError) {
    if (isApiError(submission.error) && submission.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This submission is not available"
        />
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={submission.error}
        onRetry={() => void submission.refetch()}
      />
    );
  }
  const data = submission.data;
  if (data.status !== 'pending' || !data.items || data.items.length === 0) {
    return (
      <div className="page page-narrow">
        <Notice tone="info" title="This submission can no longer be revised">
          Only submissions that wait for review can be revised.{' '}
          <Link to={submissionPath(data.id)}>Back to the submission</Link>
        </Notice>
      </div>
    );
  }
  return <RevisionEditor key={`${data.id}-${data.revision}`} submission={data} onSent={setSent} />;
}

interface Sent {
  submissionId: string;
  result: SubmitResult;
  types: Record<string, RecordType>;
}

function RevisionEditor({
  submission,
  onSent,
}: {
  submission: SubmissionDetail;
  onSent: (sent: Sent) => void;
}) {
  const initialItems = submission.items ?? [];
  const [items, setItemsState] = useState<ProposalItem[]>(initialItems);
  const [initial] = useState(() => serializeItems(initialItems));
  const [step, setStep] = useState<'edit' | 'preview'>('edit');
  const [preview, setPreview] = useState<Preview | null>(null);
  const [previewing, setPreviewing] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [limitError, setLimitError] = useState<ApiError | null>(null);
  const [showErrors, setShowErrors] = useState(false);
  const [previewedItems, setPreviewedItems] = useState<string | null>(null);
  const revise = useReviseSubmission(submission.id);
  const done = useRef(false);
  const changed = serializeItems(items) !== initial;
  const mainRef = initialItems[0]?.ref ?? '';
  const corrections = submission.phase === 'awaiting_corrections';
  // Warnings and improvements while the contributor works, checked a moment after each change.
  const quality = useRevisionQuality(submission.id, submission.revision, items, true).data;
  // Reviewers' comments on a record, field, or item show beside that place in the editor.
  const comments = useComments(submission.id, false);
  const linkNames = comparisonNames(submission.comparison, submission.linkedRecords, initialItems);
  const notes: FieldNotesData = {
    comments: comments.data?.items ?? [],
    currentRevision: submission.revision,
    itemLabel: (field, item) => describeItem(field, item, linkNames),
  };

  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) =>
      !done.current && changed && currentLocation.pathname !== nextLocation.pathname,
  );
  useBeforeUnload((event) => {
    if (changed && !done.current) event.preventDefault();
  });

  const setItems = (update: (current: ProposalItem[]) => ProposalItem[]) =>
    setItemsState((current) => update(current));

  const runPreview = async (next: ProposalItem[] = items) => {
    setProblem(null);
    for (const item of next) {
      if (!itemTitle(item)) {
        setStep('edit');
        setProblem(`Enter a ${item.type === 'video' ? 'title' : 'name'} for every record first.`);
        document.getElementById(fieldId(item.ref, primaryField(item.type)))?.focus();
        return;
      }
    }
    setPreviewing(true);
    try {
      const data = await api.previewRevision(
        submission.id,
        submission.revision,
        normalizeItems(next),
      );
      setPreview(data);
      setPreviewedItems(serializeItems(next));
      setStep('preview');
      setShowErrors(false);
      window.scrollTo(0, 0);
    } catch (error) {
      setProblem(isApiError(error) ? error.message : 'The preview could not be prepared.');
    } finally {
      setPreviewing(false);
    }
  };

  const confirm = () => {
    if (!preview?.previewToken) return;
    setProblem(null);
    setLimitError(null);
    revise.mutate(
      {
        revision: submission.revision,
        items: normalizeItems(items),
        previewToken: preview.previewToken,
      },
      {
        onSuccess: (sent) => {
          done.current = true;
          onSent({
            submissionId: submission.id,
            result: sent,
            types: Object.fromEntries(preview.records.map((record) => [record.ref, record.type])),
          });
        },
        onError: (error) => {
          if (isApiError(error) && error.code === 'limit_reached') setLimitError(error);
          else if (isApiError(error) && error.code === 'preview_outdated') {
            setProblem(
              'The catalog changed since this preview. Nothing was sent. Check the updated preview.',
            );
            void runPreview();
          } else if (isApiError(error) && error.code === 'stale_revision') {
            setProblem(
              'This submission has a newer revision, for example from another tab. Reload the page to revise the latest one.',
            );
          } else {
            setProblem(
              isApiError(error)
                ? `${error.message} Nothing was sent.`
                : 'The revision could not be sent.',
            );
          }
        },
      },
    );
  };

  const header = (
    <>
      <Link to={submissionPath(submission.id)} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to the submission
      </Link>
      <PageTitle>Revise submission</PageTitle>
      <div className="page-heading">
        <p>
          Revision {submission.revision + 1}.{' '}
          {corrections
            ? 'Sending it returns the submission to the review queue and cancels the correction deadline.'
            : 'The submission keeps waiting in review with its current revision until you send this one.'}{' '}
          Nothing is saved until then.
        </p>
      </div>
      {corrections && submission.changesRequested && (
        <Notice
          tone="warning"
          title={`Changes requested${submission.changesRequested.reviewer ? ` by ${creditedName(submission.changesRequested.reviewer)}` : ''}`}
        >
          <p className="decision-reason">{submission.changesRequested.reason}</p>
          {submission.correctionCloseAt && (
            <p>
              Send the revision by {formatDateTime(submission.correctionCloseAt)} (
              {formatRelative(submission.correctionCloseAt)}).
            </p>
          )}
        </Notice>
      )}
    </>
  );

  const leaveDialog = (
    <ConfirmDialog
      open={blocker.state === 'blocked'}
      title="Leave without sending?"
      confirmLabel="Leave"
      onConfirm={() => blocker.proceed?.()}
      onCancel={() => blocker.reset?.()}
    >
      <p>Your changes to this revision will be lost. The submission stays as it is.</p>
    </ConfirmDialog>
  );

  if (step === 'preview' && preview) {
    const stale = previewedItems !== serializeItems(items);
    const flags = preview.duplicates ?? [];
    const missing = flags.some(
      (flag) =>
        explanationProblem(flag, items.find((item) => item.ref === flag.ref)?.explanation) !== null,
    );
    const canConfirm = Boolean(preview.previewToken) && preview.errors.length === 0 && !stale;
    return (
      <div className="page page-narrow">
        {header}
        <PreviewBody
          preview={preview}
          items={items}
          mainRef={mainRef}
          editorLink={(_message, text) => (
            <button type="button" className="link-button" onClick={() => setStep('edit')}>
              {text}
            </button>
          )}
          conflictLink={(conflict, text) => (
            <a href={`#${conflictId('catalog-conflict', conflict)}`}>{text}</a>
          )}
          explanations={Object.fromEntries(items.map((item) => [item.ref, item.explanation ?? '']))}
          onExplanationChange={(ref, text) =>
            setItems((current) =>
              current.map((item) => (item.ref === ref ? { ...item, explanation: text } : item)),
            )
          }
          onUseExisting={(ref, recordId) => {
            const next = rewriteLinks(
              items.filter((item) => item.ref !== ref),
              ref,
              recordId,
            );
            setItemsState(next);
            void runPreview(next);
          }}
          showExplanationErrors={showErrors}
        />
        {limitError && <LimitNotice error={limitError} />}
        {problem && <Notice tone="warning">{problem}</Notice>}
        <div className="decision-bar">
          {stale || !canConfirm ? (
            <>
              <p>
                {stale
                  ? 'You changed the revision. Preview it again before you send it.'
                  : 'Fix the problems above, then preview again. Nothing has been sent.'}
              </p>
              <div className="row">
                <Button variant="secondary" onClick={() => setStep('edit')}>
                  Back to the editor
                </Button>
                <Button
                  variant="primary"
                  icon={<Eye />}
                  loading={previewing}
                  onClick={() => {
                    if (missing) setShowErrors(true);
                    void runPreview();
                  }}
                >
                  Preview again
                </Button>
              </div>
            </>
          ) : (
            <>
              <div className="decision-consequence">
                <strong>Nothing is published yet</strong>
                <p>
                  The revision replaces the proposal reviewers see. It passes the same checks as a
                  new submission, and all its records are still decided together.
                </p>
              </div>
              <div className="row">
                <Button variant="secondary" onClick={() => setStep('edit')}>
                  Back to the editor
                </Button>
                <Button
                  variant="primary"
                  icon={<Send />}
                  onClick={confirm}
                  loading={revise.isPending}
                >
                  Submit for review
                </Button>
              </div>
            </>
          )}
        </div>
        {leaveDialog}
      </div>
    );
  }

  return (
    <div className="page">
      {header}
      <form
        className="editor"
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          void runPreview();
        }}
      >
        <FieldNotesContext.Provider value={notes}>
          <ProposalEditor
            items={items}
            setItems={setItems}
            mainRef={mainRef}
            notices={
              <>
                <EditorQuality quality={quality} items={items} />
                {problem && <Notice tone="warning">{problem}</Notice>}
              </>
            }
          />
        </FieldNotesContext.Provider>
        <div className="editor-bar">
          <p className="editor-status" role="status">
            {changed ? 'Changes not sent yet' : 'No changes yet'}
          </p>
          <div className="editor-bar-actions">
            <ButtonLink to={submissionPath(submission.id)} variant="secondary">
              Cancel
            </ButtonLink>
            <Button
              type="submit"
              variant="primary"
              icon={<Eye />}
              loading={previewing}
              disabled={!changed}
            >
              Preview changes
            </Button>
          </div>
        </div>
      </form>
      {leaveDialog}
    </div>
  );
}
