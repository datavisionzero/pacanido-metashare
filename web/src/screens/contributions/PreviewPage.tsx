import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { ArrowLeft, CircleCheck, FileQuestion, Send, Upload } from 'lucide-react';
import {
  isApiError,
  useDraft,
  usePreview,
  useSubmitDraft,
  type Preview,
  type PreviewMessage,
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
import { recordPath } from '../../lib/records';
import { draftPath } from '../../lib/records';
import { ProposalComparison } from './comparison';
import './Contributions.css';

const OUTCOME = {
  submit_for_review: {
    label: 'Submit for review',
    icon: <Send />,
    title: 'Nothing is published yet',
    explanation:
      'A Moderator or Administrator reviews the proposal first. Until then the catalog stays unchanged and only you and reviewers can see it.',
  },
  publish_now: {
    label: 'Publish now',
    icon: <Upload />,
    title: 'This publishes without review',
    explanation:
      'The changes go live at once for every member and for connected libraries on their next update.',
  },
} as const;

// Preview errors about the published record rather than a field. The editor cannot fix them.
const RECORD_ISSUES = new Set(['record_locked', 'base_revision_outdated', 'record_not_found']);

/**
 * The required preview before a proposal is submitted or published. It always shows a fresh
 * comparison for the saved draft version, so any edit in the editor requires a new preview.
 */
export function PreviewPage() {
  const { draftId = '' } = useParams();
  useDocumentTitle('Preview changes');
  const draft = useDraft(draftId);
  const preview = usePreview(draftId, draft.data?.version);
  const submit = useSubmitDraft();
  const [result, setResult] = useState<SubmitResult | null>(null);
  const [problem, setProblem] = useState<{ tone: 'warning' | 'danger'; text: string } | null>(null);
  const [types, setTypes] = useState<Record<string, RecordType>>({});

  if (result) return <SubmitSuccess result={result} types={types} />;

  if (draft.isPending) {
    return <LoadingState label="Preparing the preview" />;
  }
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
  const version = draft.data.version;
  const outcome = OUTCOME[data.outcome];
  const canConfirm = Boolean(data.previewToken) && data.errors.length === 0;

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
          if (error.code === 'preview_outdated') {
            setProblem({
              tone: 'warning',
              text: 'The draft or the published catalog changed since this preview. Nothing was sent. Check the updated preview below and confirm again.',
            });
            void draft.refetch().then(() => preview.refetch());
          } else if (error.code === 'records_locked') {
            setProblem({
              tone: 'warning',
              text: `${error.message} Your draft is kept. You can submit it once the other submission is decided.`,
            });
            void preview.refetch();
          } else if (error.code === 'base_revision_outdated') {
            setProblem({
              tone: 'warning',
              text: `${error.message} Your draft is kept until you discard it.`,
            });
            void preview.refetch();
          } else if (error.code === 'name_taken') {
            setProblem({
              tone: 'danger',
              text: `${error.message} Choose a different name in the editor.`,
            });
            void preview.refetch();
          } else if (error.code === 'draft_not_found') {
            setProblem({
              tone: 'warning',
              text: 'This draft was already submitted or discarded, for example in another tab. Check My contributions.',
            });
          } else if (error.code === 'validation_failed') {
            setProblem({
              tone: 'danger',
              text: 'Some values need attention. The preview below shows what to fix.',
            });
            void preview.refetch();
          } else {
            setProblem({ tone: 'danger', text: `${error.message} Your draft is kept.` });
          }
        },
      },
    );
  };

  const fieldLink = (message: PreviewMessage) => {
    if (RECORD_ISSUES.has(message.code)) {
      const record = data.records.find((entry) => entry.ref === message.ref);
      return (
        <>
          {record ? <strong>{record.title}: </strong> : null}
          {message.message}{' '}
          {record?.action === 'edit' && (
            <Link to={recordPath(record.type, record.ref)}>Open the published record</Link>
          )}
        </>
      );
    }
    return (
      <Link to={draftPath(draftId)} state={{ focusField: message.field ?? undefined }}>
        {message.message}
      </Link>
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
        <p>Check every affected record before you confirm.</p>
      </div>

      {data.errors.length > 0 && (
        <div className="error-summary" role="alert">
          <h2>Fix these before you continue</h2>
          <ul>
            {data.errors.map((message, index) => (
              <li key={`${message.code}-${index}`}>{fieldLink(message)}</li>
            ))}
          </ul>
        </div>
      )}
      {data.warnings.length > 0 && (
        <Notice tone="warning" title="Check before you continue">
          <ul className="message-list">
            {data.warnings.map((message, index) => (
              <li key={`${message.code}-${index}`}>{message.message}</li>
            ))}
          </ul>
        </Notice>
      )}

      <ProposalComparison
        records={data.records}
        link={(record) =>
          record.action === 'edit' ? (
            <Link to={recordPath(record.type, record.ref)}>Open the published record</Link>
          ) : null
        }
      />

      {problem && <Notice tone={problem.tone}>{problem.text}</Notice>}

      <div className="decision-bar">
        {canConfirm ? (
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
            <p>Fix the problems above in the editor, then preview again.</p>
            <ButtonLink to={draftPath(draftId)} variant="primary">
              Back to the editor
            </ButtonLink>
          </>
        )}
      </div>
    </div>
  );
}

function SubmitSuccess({
  result,
  types,
}: {
  result: SubmitResult;
  types: Record<string, RecordType>;
}) {
  useDocumentTitle(result.outcome === 'submitted' ? 'Submitted for review' : 'Published');
  if (result.outcome === 'submitted') {
    return (
      <div className="page page-narrow">
        <EmptyState
          icon={<CircleCheck />}
          headingLevel={1}
          title="Submitted for review"
          actions={
            <>
              <ButtonLink
                to={`/contributions/submissions/${encodeURIComponent(result.submissionId)}`}
                variant="primary"
              >
                View the submission
              </ButtonLink>
              <ButtonLink to="/contributions" variant="secondary">
                My contributions
              </ButtonLink>
            </>
          }
        >
          <p>
            A Moderator or Administrator reviews it next. The catalog stays unchanged until it is
            approved. You find its status under My contributions → Pending.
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
