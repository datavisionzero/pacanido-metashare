import { useState, type ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { ArrowLeft, CircleCheck, FileQuestion, Send, Upload } from 'lucide-react';
import {
  archiveApi,
  isApiError,
  useDraft,
  usePreview,
  useSaveDraft,
  useSubmitDraft,
  type ApiError,
  type ArchivedRecordView,
  type Preview,
  type ProposalItem,
  type RecordType,
  type SubmitResult,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  EmptyState,
  LoadingState,
  Notice,
  ServiceFailureState,
} from '../../components';
import { normalizeItems, rewriteLinks } from '../../lib/proposal';
import {
  includeForReactivation as withReactivation,
  replaceWithReactivation,
} from '../../lib/reactivation';
import { draftPath, recordPath, submissionPath } from '../../lib/records';
import { holderText } from './claimHolderText';
import { conflictId } from './conflicts';
import { explanationProblem } from './duplicates';
import { LimitNotice } from './LimitNotice';
import { PreviewBody } from './PreviewBody';
import './Contributions.css';

const OUTCOME = {
  submit_for_review: {
    label: 'Submit for review',
    icon: <Send />,
    title: 'Nothing is published yet',
    explanation:
      'A Moderator or Administrator reviews the whole proposal and decides all its records together. Until then the catalog stays unchanged and only you and reviewers can see it.',
  },
  publish_now: {
    label: 'Publish now',
    icon: <Upload />,
    title: 'This publishes without review',
    explanation:
      'All records of this proposal go live at once for every member and for connected libraries on their next update.',
  },
} as const;

type Problem = { tone: 'warning' | 'danger'; text: ReactNode } | { limit: ApiError };

/** The explanations stored in the draft, by reference. */
function explanationsOf(items: readonly ProposalItem[]): Record<string, string> {
  return Object.fromEntries(items.map((item) => [item.ref, item.explanation ?? '']));
}

/**
 * The required preview before a proposal is submitted or published. It always shows a fresh
 * comparison for the saved draft version, so any edit, including an explanation, requires a new
 * preview before confirmation.
 */
export function PreviewPage() {
  const { draftId = '' } = useParams();
  useDocumentTitle('Preview changes');
  const draft = useDraft(draftId);
  const preview = usePreview(draftId, draft.data?.version);
  const submit = useSubmitDraft();
  const save = useSaveDraft();
  const [result, setResult] = useState<SubmitResult | null>(null);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [types, setTypes] = useState<Record<string, RecordType>>({});
  const [edited, setEdited] = useState<Record<string, string>>({});
  const [showErrors, setShowErrors] = useState(false);

  if (result) return <SubmitSuccess result={result} types={types} />;

  if (draft.isPending) return <LoadingState label="Preparing the preview" />;
  if (draft.isError) {
    if (isApiError(draft.error) && draft.error.status === 404) {
      return (
        <EmptyState
          icon={<FileQuestion />}
          headingLevel={1}
          title="This draft is not available"
          actions={
            <ButtonLink to="/contributions" variant="secondary">
              Go to My contributions
            </ButtonLink>
          }
        >
          <p>It may have been submitted or discarded already.</p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={draft.error}
        onRetry={() => void draft.refetch()}
      />
    );
  }
  if (preview.isPending) return <LoadingState label="Preparing the preview" />;
  if (preview.isError) {
    if (isApiError(preview.error) && preview.error.code === 'draft_conflict') {
      return (
        <div className="page page-narrow">
          <div className="page-heading">
            <h1>Preview changes</h1>
          </div>
          <Notice
            tone="warning"
            title="This draft changed in another tab or on another device"
            actions={
              <Button
                variant="primary"
                size="small"
                onClick={() => void draft.refetch()}
                loading={draft.isFetching}
              >
                Preview the latest version
              </Button>
            }
          >
            The preview always shows the latest saved draft. Check it again before you confirm.
          </Notice>
        </div>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={preview.error}
        onRetry={() => void preview.refetch()}
        retrying={preview.isFetching}
      />
    );
  }

  const data: Preview = preview.data;
  const items = draft.data.items;
  const version = draft.data.version;
  const mainRef = items[0]?.ref;
  const outcome = OUTCOME[data.outcome];
  const stored = explanationsOf(items);
  const explanations = { ...stored, ...edited };
  const explanationsChanged = Object.entries(edited).some(
    ([ref, text]) => (stored[ref] ?? '') !== text,
  );
  const flags = data.duplicates ?? [];
  const missing = flags.some((flag) => explanationProblem(flag, explanations[flag.ref]) !== null);
  const canConfirm = Boolean(data.previewToken) && data.errors.length === 0 && !explanationsChanged;

  /** Saves a changed proposal; the new draft version brings a fresh preview. */
  const saveItems = (next: ProposalItem[], done: string) => {
    setProblem(null);
    save.mutate(
      { draftId, version, items: normalizeItems(next) },
      {
        onSuccess: () => {
          setEdited({});
          setShowErrors(false);
          setProblem({
            tone: 'warning',
            text: `${done} Check the updated preview before you confirm.`,
          });
        },
        onError: (error) => {
          if (isApiError(error) && error.code === 'draft_conflict') {
            setProblem({
              tone: 'warning',
              text: 'The draft changed elsewhere. The latest version is shown; enter your changes again.',
            });
            void draft.refetch();
          } else {
            setProblem({
              tone: 'danger',
              text: isApiError(error) ? error.message : 'The draft could not be saved.',
            });
          }
        },
      },
    );
  };

  const saveExplanations = () => {
    if (missing) {
      setShowErrors(true);
      return;
    }
    saveItems(
      items.map((item) => {
        const text = explanations[item.ref];
        return text === undefined ? item : { ...item, explanation: text };
      }),
      'Your explanations were saved.',
    );
  };

  const useExisting = (ref: string, recordId: string, name: string) => {
    saveItems(
      rewriteLinks(
        items.filter((item) => item.ref !== ref),
        ref,
        recordId,
      ),
      `The proposal now links to the published record ${name}.`,
    );
  };

  const requestReactivation = (ref: string, recordId: string) => {
    setProblem(null);
    archiveApi
      .getArchivedForContributor(recordId)
      .then((view) => {
        if (view.reactivationOpen) {
          setProblem({
            tone: 'warning',
            text: `A reactivation of “${view.title}” is already waiting for review. Link it after that decision, or explain why your record is different.`,
          });
          return;
        }
        saveItems(
          replaceWithReactivation(items, ref, view),
          `The proposal now reactivates the archived record ${view.title} instead of creating a new one.`,
        );
      })
      .catch((error: unknown) =>
        setProblem({
          tone: 'danger',
          text: isApiError(error) ? error.message : 'The archived record could not be loaded.',
        }),
      );
  };

  const includeForReactivation = (view: ArchivedRecordView) =>
    saveItems(withReactivation(items, view), `The proposal now also reactivates ${view.title}.`);

  const confirm = () => {
    if (!data.previewToken) return;
    setProblem(null);
    submit.mutate(
      { draftId, version, previewToken: data.previewToken },
      {
        onSuccess: (submitted) => {
          setTypes(Object.fromEntries(data.records.map((record) => [record.ref, record.type])));
          setResult(submitted);
        },
        onError: (error) => {
          if (!isApiError(error)) {
            setProblem({ tone: 'danger', text: 'The proposal could not be sent. Try again.' });
            return;
          }
          if (error.code === 'limit_reached') {
            setProblem({ limit: error });
          } else if (error.code === 'preview_outdated') {
            setProblem({
              tone: 'warning',
              text: 'The draft or the published catalog changed since this preview. Nothing was sent. Check the updated preview below and confirm again.',
            });
            void draft.refetch().then(() => preview.refetch());
          } else if (error.code === 'records_locked') {
            setProblem({
              tone: 'warning',
              text: `${error.message} Nothing was sent and your draft is kept. You can submit it once the other submission is decided.`,
            });
            void preview.refetch();
          } else if (error.code === 'draft_not_found') {
            setProblem({
              tone: 'warning',
              text: 'This draft was already submitted or discarded, for example in another tab. Check My contributions.',
            });
          } else {
            setProblem({ tone: 'danger', text: `${error.message} Your draft is kept.` });
            void preview.refetch();
          }
        },
      },
    );
  };

  return (
    <div className="page page-narrow">
      <Link to={draftPath(draftId)} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to the editor
      </Link>
      <div className="page-heading">
        <h1>Preview changes</h1>
        <p>Check every affected record before you confirm. They are decided together.</p>
      </div>

      <PreviewBody
        preview={data}
        items={items}
        mainRef={mainRef}
        editorLink={(message, text) => (
          <Link
            to={draftPath(draftId)}
            state={{
              focusRef: message.ref ?? undefined,
              focusField: message.field ?? undefined,
              focusMessage: message.field
                ? message.holder
                  ? `${message.message} ${holderText(message.holder)}`
                  : message.message
                : undefined,
            }}
          >
            {text}
          </Link>
        )}
        conflictLink={(conflict, text) => (
          <Link
            to={draftPath(draftId)}
            state={{ focusConflict: conflictId('catalog-conflict', conflict) }}
          >
            {text}
          </Link>
        )}
        explanations={explanations}
        onExplanationChange={(ref, text) => setEdited((current) => ({ ...current, [ref]: text }))}
        onUseExisting={useExisting}
        onRequestReactivation={requestReactivation}
        onIncludeForReactivation={includeForReactivation}
        showExplanationErrors={showErrors}
      />

      {problem &&
        ('limit' in problem ? (
          <LimitNotice error={problem.limit} />
        ) : (
          <Notice tone={problem.tone}>{problem.text}</Notice>
        ))}

      <div className="decision-bar">
        {explanationsChanged ||
        data.errors.some((error) => error.code === 'explanation_required') ? (
          <>
            <p>
              Save your explanations to get a fresh preview. Any change needs a new preview before
              you confirm.
            </p>
            <div className="row">
              <ButtonLink to={draftPath(draftId)} variant="secondary">
                Back to the editor
              </ButtonLink>
              <Button variant="primary" onClick={saveExplanations} loading={save.isPending}>
                Save explanations and preview again
              </Button>
            </div>
          </>
        ) : canConfirm ? (
          <>
            <div className="decision-consequence">
              <strong>{outcome.title}</strong>
              <p>{outcome.explanation}</p>
            </div>
            <div className="row">
              <ButtonLink to={draftPath(draftId)} variant="secondary">
                Back to the editor
              </ButtonLink>
              <Button
                variant="primary"
                icon={outcome.icon}
                onClick={confirm}
                loading={submit.isPending || preview.isFetching}
              >
                {outcome.label}
              </Button>
            </div>
          </>
        ) : (
          <>
            <p>Fix the problems above, then preview again. Nothing has been sent.</p>
            <ButtonLink to={draftPath(draftId)} variant="primary">
              Back to the editor
            </ButtonLink>
          </>
        )}
      </div>
    </div>
  );
}

export function SubmitSuccess({
  result,
  types,
}: {
  result: SubmitResult;
  types: Record<string, RecordType>;
}) {
  useDocumentTitle(
    result.outcome === 'published'
      ? 'Published'
      : result.outcome === 'revised'
        ? 'Revision submitted'
        : 'Submitted for review',
  );
  if (result.outcome === 'submitted' || result.outcome === 'revised') {
    return (
      <div className="page page-narrow">
        <EmptyState
          icon={<CircleCheck />}
          headingLevel={1}
          title={result.outcome === 'revised' ? 'Revision submitted' : 'Submitted for review'}
          actions={
            <>
              <ButtonLink to={submissionPath(result.submissionId)} variant="primary">
                View the submission
              </ButtonLink>
              <ButtonLink to="/contributions?tab=pending" variant="secondary">
                My contributions
              </ButtonLink>
            </>
          }
        >
          <p>
            A Moderator or Administrator reviews it next and decides all its records together. The
            catalog stays unchanged until it is approved. You find its status under My contributions
            → Pending.
          </p>
        </EmptyState>
      </div>
    );
  }
  const published = Object.entries(result.recordIds);
  const first = published[0];
  return (
    <div className="page page-narrow">
      <EmptyState
        icon={<CircleCheck />}
        headingLevel={1}
        title="Published"
        actions={
          <>
            {first && (
              <ButtonLink to={recordPath(types[first[0]] ?? 'video', first[1])} variant="primary">
                {published.length > 1
                  ? 'Open the first published record'
                  : 'Open the published record'}
              </ButtonLink>
            )}
            <ButtonLink to="/contributions" variant="secondary">
              My contributions
            </ButtonLink>
          </>
        }
      >
        <p>
          The changes are live. Members see them now, and connected libraries on their next update.
        </p>
      </EmptyState>
    </div>
  );
}
