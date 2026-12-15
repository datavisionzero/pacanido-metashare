import { useState, type SubmitEvent } from 'react';
import {
  isApiError,
  useDecideContent,
  type ContentDecision,
  type ContentDecisionKind,
  type ContentDecisionRequest,
  type ContentReviewArea,
  type RecordType,
  type ReportedSubjectDetail,
} from '../../api';
import { Button, Checkbox, Dialog, Fieldset, Notice, RadioGroup, TextArea } from '../../components';
import { characterCount } from '../../lib/forms';
import { formatCount } from '../../lib/format';
import { DISMISS_CONSEQUENCE, hideConsequence, reportFieldLabel } from './reportLabels';

const REASON_MAX = 2000;

/** Codes that mean the reports were settled elsewhere: the page shows the latest state instead of the form. */
const SETTLED_CODES: ReadonlySet<string> = new Set(['no_open_reports']);

interface ContentDecisionFormProps {
  area: ContentReviewArea;
  detail: ReportedSubjectDetail;
  recordType?: RecordType;
  /** For a record report: the fields a hide can be narrowed to. */
  fieldChoices?: readonly string[];
  onDecided: (decision: ContentDecision) => void;
  onSettled: (message: string) => void;
}

/**
 * One decision on every open report of a subject: **Dismiss** or **Hide**, with a required reason the reporters see.
 * The consequence is stated in plain words before the reviewer confirms.
 */
export function ContentDecisionForm({
  area,
  detail,
  recordType,
  fieldChoices = [],
  onDecided,
  onSettled,
}: ContentDecisionFormProps) {
  const decide = useDecideContent(area, detail.subjectKey);
  const [decision, setDecision] = useState<ContentDecisionKind>('dismiss');
  const [scope, setScope] = useState<'whole' | 'fields'>('whole');
  const [fields, setFields] = useState<string[]>([]);
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<{ reason?: string; fields?: string }>({});
  const [confirming, setConfirming] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const open = detail.reports.filter((report) => report.status === 'open').length;
  const narrowable = detail.kind === 'record' && fieldChoices.length > 0;
  const chosenFields = decision === 'hide' && narrowable && scope === 'fields' ? fields : [];

  const consequence =
    decision === 'dismiss'
      ? [DISMISS_CONSEQUENCE]
      : hideConsequence(detail.kind, {
          field: detail.field,
          recordType,
          imagePurpose: detail.material.imagePurpose,
          fields: chosenFields,
        });

  const review = (event: SubmitEvent) => {
    event.preventDefault();
    const found: typeof errors = {};
    const text = reason.trim();
    if (!text) found.reason = 'Give a reason for this decision. The reporters see it.';
    else if (characterCount(text) > REASON_MAX) {
      found.reason = `Use at most ${REASON_MAX.toLocaleString('en-US')} characters.`;
    }
    if (decision === 'hide' && narrowable && scope === 'fields' && fields.length === 0) {
      found.fields = 'Choose at least one field to hide.';
    }
    setErrors(found);
    if (found.reason) document.getElementById('content-decision-reason')?.focus();
    if (Object.keys(found).length > 0) return;
    setProblem(null);
    setConfirming(true);
  };

  const send = () => {
    const body: ContentDecisionRequest = { decision, reason: reason.trim() };
    if (chosenFields.length > 0) body.fields = chosenFields;
    setProblem(null);
    decide.mutate(body, {
      onSuccess: (result) => {
        setConfirming(false);
        onDecided(result);
      },
      onError: (error) => {
        if (isApiError(error) && SETTLED_CODES.has(error.code)) {
          setConfirming(false);
          onSettled(error.message);
          return;
        }
        const reasonError = isApiError(error)
          ? error.fields.find((field) => field.field === 'reason')
          : undefined;
        if (reasonError) {
          setErrors({ reason: reasonError.message });
          setConfirming(false);
          return;
        }
        setProblem(
          isApiError(error)
            ? (error.fields[0]?.message ?? error.message)
            : 'The decision could not be saved.',
        );
      },
    });
  };

  const verb = decision === 'dismiss' ? 'Dismiss' : 'Hide';
  return (
    <section className="decision-form" aria-labelledby="content-decision-heading">
      <h2 id="content-decision-heading">Decision</h2>
      <p className="text-secondary">
        {open <= 1
          ? 'One decision resolves the open report on this content.'
          : `One decision resolves all ${formatCount(open, 'open report')} on this content.`}
      </p>
      <form className="stack" noValidate onSubmit={review}>
        <RadioGroup
          legend="What should happen to the content?"
          name="content-decision"
          value={decision}
          onChange={setDecision}
          options={[
            { value: 'dismiss', label: 'Dismiss', description: 'Keep the content as it is.' },
            {
              value: 'hide',
              label: 'Hide',
              description: 'Hide the content from members. You can reverse this later.',
            },
          ]}
        />
        {decision === 'hide' && narrowable && (
          <RadioGroup
            legend="What to hide"
            name="content-decision-scope"
            value={scope}
            onChange={setScope}
            options={[
              { value: 'whole', label: 'The whole record' },
              { value: 'fields', label: 'Only some fields' },
            ]}
          />
        )}
        {decision === 'hide' && narrowable && scope === 'fields' && (
          <Fieldset legend="Fields to hide" error={errors.fields}>
            {fieldChoices.map((name) => (
              <Checkbox
                key={name}
                label={reportFieldLabel(name, recordType)}
                checked={fields.includes(name)}
                onChange={(event) => {
                  const checked = event.target.checked;
                  setFields((current) =>
                    checked ? [...current, name] : current.filter((item) => item !== name),
                  );
                  setErrors((current) => ({ ...current, fields: undefined }));
                }}
              />
            ))}
          </Fieldset>
        )}
        <Consequence lines={consequence} />
        <TextArea
          id="content-decision-reason"
          label="Reason"
          hint="The reporters see this reason with the outcome. Other reporters are never named."
          rows={3}
          value={reason}
          onChange={(event) => {
            setReason(event.target.value);
            setErrors((current) => ({ ...current, reason: undefined }));
          }}
          error={errors.reason}
          maxLength={REASON_MAX + 200}
        />
        <div className="row">
          <Button type="submit" variant={decision === 'hide' ? 'danger' : 'primary'}>
            {verb}…
          </Button>
        </div>
      </form>

      <Dialog
        open={confirming}
        onClose={() => setConfirming(false)}
        dismissible={!decide.isPending}
        size="small"
        title={decision === 'dismiss' ? 'Dismiss the reports?' : 'Hide this content?'}
        footer={
          <>
            <Button
              variant="secondary"
              onClick={() => setConfirming(false)}
              disabled={decide.isPending}
              data-autofocus
            >
              Cancel
            </Button>
            <Button
              variant={decision === 'hide' ? 'danger' : 'primary'}
              onClick={send}
              loading={decide.isPending}
            >
              {verb}
            </Button>
          </>
        }
      >
        <div className="stack">
          <Consequence lines={consequence} />
          <div className="kept-text">
            <p className="text-meta">Reason for the reporters</p>
            <p className="content-text">{reason.trim()}</p>
          </div>
          {problem && <Notice tone="danger">{problem}</Notice>}
        </div>
      </Dialog>
    </section>
  );
}

export function Consequence({ lines }: { lines: readonly string[] }) {
  return (
    <div className="consequence" aria-live="polite">
      <ul className="consequence-list">
        {lines.map((line) => (
          <li key={line}>{line}</li>
        ))}
      </ul>
    </div>
  );
}
