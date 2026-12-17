import { useState, type SubmitEvent } from 'react';
import { Link } from 'react-router';
import {
  isApiError,
  useOwnContentReports,
  useReportContent,
  type ContentReportRequest,
  type OwnContentReport,
  type RecordType,
} from '../../api';
import { Button, Dialog, Notice, Select, TextArea, useToast } from '../../components';
import { characterCount, tooLong } from '../../lib/forms';
import { formatWait } from '../../lib/format';
import { OWN_CONTENT_REPORTS_PATH, reportFieldLabel, subjectText } from './reportLabels';

const EXPLANATION_MAX = 2000;
const WHOLE_RECORD = '';

/** What a member reports. A record report may offer a choice of fields, such as the fields of one section. */
export type ReportTarget =
  | {
      kind: 'record';
      recordId: string;
      recordType: RecordType;
      title: string;
      /** Fields the member can choose instead of the whole record, in display order. */
      fields?: readonly string[];
      /** Preselects a field; with `fields` but without `allowWhole`, one of them must be chosen. */
      field?: string;
      allowWhole?: boolean;
    }
  | { kind: 'image'; imageId: string; title: string; label: string }
  | { kind: 'profile'; username: string };

interface ReportContentDialogProps {
  target: ReportTarget | null;
  onClose: () => void;
}

/** The subject key the server derives for a target, to find the member's own open report on it. */
function keyOf(target: ReportTarget, field: string): string | null {
  switch (target.kind) {
    case 'record':
      return field ? `field:${target.recordId}:${field}` : `record:${target.recordId}`;
    case 'image':
      return `image:${target.imageId}`;
    case 'profile':
      return null;
  }
}

function findOpen(
  reports: readonly OwnContentReport[],
  target: ReportTarget,
  field: string,
): OwnContentReport | undefined {
  const key = keyOf(target, field);
  return reports.find(
    (report) =>
      report.status === 'open' &&
      (key
        ? report.subjectKey === key
        : target.kind === 'profile' &&
          report.kind === 'profile' &&
          report.username?.toLowerCase() === target.username.toLowerCase()),
  );
}

/**
 * Report a record, one of its fields, an image, or a member profile. The dialog names the reported item, asks for a
 * short explanation, and says that a report alone changes nothing. Reporting the same item again updates the open
 * report's explanation; the hourly limit and other refusals are explained in place.
 */
export function ReportContentDialog({ target, onClose }: ReportContentDialogProps) {
  if (!target) return null;
  return <OpenReportDialog key={JSON.stringify(target)} target={target} onClose={onClose} />;
}

function OpenReportDialog({ target, onClose }: { target: ReportTarget; onClose: () => void }) {
  const report = useReportContent();

  const toast = useToast();
  const choices = target.kind === 'record' ? (target.fields ?? []) : [];
  const allowWhole = target.kind === 'record' && (target.allowWhole ?? choices.length === 0);
  const [field, setField] = useState<string>(
    target.kind === 'record'
      ? (target.field ?? (allowWhole ? WHOLE_RECORD : (choices[0] ?? '')))
      : '',
  );
  const [explanation, setExplanation] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [problem, setProblem] = useState<{ title: string; text: string } | null>(null);

  const own = useOwnContentReports(
    true,
    keyOf(target, field) ?? undefined,
    target.kind === 'profile' ? target.username : undefined,
  );
  const existing = own.data ? findOpen(own.data.items, target, field) : undefined;
  const handlers = target.kind === 'profile' ? 'Administrators' : 'Moderators and Administrators';

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const text = explanation.trim();
    setProblem(null);
    if (!text) {
      setError('Explain briefly what is wrong with this content.');
      document.getElementById('content-report-explanation')?.focus();
      return;
    }
    if (characterCount(text) > EXPLANATION_MAX) {
      setError(tooLong(text, EXPLANATION_MAX));
      document.getElementById('content-report-explanation')?.focus();
      return;
    }
    const body: ContentReportRequest =
      target.kind === 'record'
        ? field
          ? { kind: 'field', recordId: target.recordId, field, explanation: text }
          : { kind: 'record', recordId: target.recordId, explanation: text }
        : target.kind === 'image'
          ? { kind: 'image', imageId: target.imageId, explanation: text }
          : { kind: 'profile', username: target.username, explanation: text };
    report.mutate(body, {
      onSuccess: (result) => {
        toast.show({
          message:
            result.outcome === 'updated'
              ? 'Your open report was updated with the new explanation.'
              : 'Report sent. Nothing changes until a reviewer decides.',
        });
        onClose();
      },
      onError: (failure) => {
        if (!isApiError(failure)) {
          setProblem({
            title: 'The report was not sent',
            text: 'Check your connection and try again.',
          });
          return;
        }
        if (failure.code === 'too_many_reports') {
          setProblem({
            title: 'You reached the hourly limit',
            text: `You can send at most 20 new reports per hour. ${
              failure.retryAfter
                ? `Try again in ${formatWait(failure.retryAfter)}.`
                : 'Try again later.'
            } You can still update the explanation of a report you already sent.`,
          });
          return;
        }
        if (failure.code === 'subject_not_found') {
          setProblem({
            title: 'This content can no longer be reported',
            text: 'It was changed or removed since you opened the page. Reload the page to see its current state.',
          });
          return;
        }
        const explanationError = failure.fields.find((item) => item.field === 'explanation');
        if (explanationError) {
          setError(explanationError.message);
          return;
        }
        setProblem({
          title: 'The report was not sent',
          text: failure.fields[0]?.message ?? failure.message,
        });
      },
    });
  };

  const item =
    target.kind === 'record'
      ? subjectText({
          kind: field ? 'field' : 'record',
          field,
          recordType: target.recordType,
          title: target.title,
        })
      : target.kind === 'image'
        ? `${target.label} of “${target.title}”`
        : subjectText({ kind: 'profile', username: target.username });

  return (
    <Dialog
      open
      onClose={onClose}
      title="Report content"
      dismissible={!report.isPending}
      className="report-dialog"
      description={
        <p>
          Tell the reviewers what breaks the community rules. A report alone changes nothing that
          members see: {handlers} decide, and you find the outcome in{' '}
          <Link to={OWN_CONTENT_REPORTS_PATH}>My reports</Link>. Other members never see your
          report.
        </p>
      }
    >
      <form className="stack" noValidate onSubmit={submit}>
        <div className="report-subject">
          <p className="text-meta">You report</p>
          <p className="report-subject-name">{item}</p>
        </div>
        {target.kind === 'record' && choices.length > 0 && (
          <Select
            id="content-report-field"
            label="What is wrong?"
            value={field}
            onChange={(event) => setField(event.target.value)}
            options={[
              ...(allowWhole ? [{ value: WHOLE_RECORD, label: 'The whole record' }] : []),
              ...choices.map((name) => ({
                value: name,
                label: reportFieldLabel(name, target.recordType),
              })),
            ]}
          />
        )}
        {existing && (
          <Notice tone="info" title="You already reported this">
            Sending again replaces the explanation of your open report. It does not count as a new
            report.
          </Notice>
        )}
        <TextArea
          id="content-report-explanation"
          label="Explanation"
          hint="For example: the description contains insults, or the image shows something unrelated."
          rows={4}
          value={explanation}
          onChange={(event) => {
            setExplanation(event.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          limit={EXPLANATION_MAX}
          data-autofocus
        />
        {problem && (
          <Notice tone="danger" title={problem.title}>
            {problem.text}
          </Notice>
        )}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={onClose} disabled={report.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={report.isPending}>
            {existing ? 'Update report' : 'Send report'}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
