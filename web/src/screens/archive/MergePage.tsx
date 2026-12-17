import { ScrollFooter, ListCount } from '../../components';
import { PageTitle } from '../../app/shell/PageTitle';
import { useCallback, useEffect, useMemo, useState, type SubmitEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { ArrowLeft, ArrowLeftRight, Combine } from 'lucide-react';
import {
  isApiError,
  useMergeRecords,
  useMerges,
  usePreviewMerge,
  useRecord,
  useRecords,
  type MergeChoices,
  type MergeField,
  type MergePreview,
  type MergeSide,
  type PreviewMessage,
  type RecordType,
  type RecordView,
} from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import {
  Badge,
  Button,
  Checkbox,
  EmptyState,
  LoadingState,
  Notice,
  TextArea,
  useToast,
  creditedName,
} from '../../components';
import { formatCount, formatDateTime } from '../../lib/format';
import { documentTitle, fieldLabel, recordPath, typeLabel } from '../../lib/records';
import { linksOf } from '../../lib/recordSchema';
import { describeValue } from '../contributions/values';
import { VideoPicker, type PickedVideo } from '../hashes/VideoPicker';
import { reasonProblem } from './archiveLabels';
import { fieldSide, mergeSummary, withFieldChoice } from './archiveLogic';
import './Archive.css';

/** Refusals that mean the preview is outdated: the page reloads it and keeps the typed reason. */
const STALE_CODES: ReadonlySet<string> = new Set([
  'merge_outdated',
  'records_locked',
  'record_locked',
  'merge_choices_required',
  'version_limit_reached',
  'record_not_published',
]);

/** Review → Merge duplicates: compare two published records of one type, choose values, and merge with a reason. */
export function MergePage() {
  useDocumentTitle('Merge duplicates');
  const [params] = useSearchParams();
  const keepId = params.get('keep') ?? '';
  const duplicateId = params.get('duplicate') ?? '';
  const keep = useRecord(keepId);
  if (!keepId) {
    return (
      <EmptyState icon={<Combine />} headingLevel={1} title="Choose a record to merge">
        <p>Open a published record and choose Manage → Merge with a duplicate.</p>
      </EmptyState>
    );
  }
  if (keep.isPending) return <LoadingState label="Loading the record" />;
  if (keep.isError) {
    return (
      <EmptyState icon={<Combine />} headingLevel={1} title="This record cannot be merged">
        <p>
          {isApiError(keep.error) && keep.error.status === 404
            ? 'Only published records can be merged.'
            : 'The record could not be loaded. Try again.'}
        </p>
      </EmptyState>
    );
  }
  return <Merge key={keep.data.id} first={keep.data} duplicateId={duplicateId || null} />;
}

function Merge({ first, duplicateId }: { first: RecordView; duplicateId: string | null }) {
  const navigate = useNavigate();
  const toast = useToast();
  const type = first.type;
  const singular = typeLabel(type).toLowerCase();
  const { records: preselectedRecords } = useRecords(duplicateId ? [duplicateId] : []);
  const preselected = duplicateId ? (preselectedRecords.get(duplicateId) ?? null) : null;
  // Undefined until the reviewer picks: a duplicate named in the link is chosen until then.
  const [picked, setPicked] = useState<PickedVideo | null | undefined>(undefined);
  const [keepFirst, setKeepFirst] = useState(true);
  const [choices, setChoices] = useState<MergeChoices>({});
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const preview = usePreviewMerge();
  const merge = useMergeRecords();
  const merges = useMerges(first.id);

  const other: PickedVideo | null =
    picked !== undefined
      ? picked
      : preselected && preselected.type === type && preselected.id !== first.id
        ? { id: preselected.id, title: documentTitle(preselected.document) }
        : null;

  const survivorId = other ? (keepFirst ? first.id : other.id) : null;
  const retiredId = other ? (keepFirst ? other.id : first.id) : null;
  const runPreview = preview.mutate;

  const refresh = useCallback(
    (next: MergeChoices) => {
      if (!survivorId || !retiredId) return;
      runPreview({ survivorId, retiredId, choices: next });
    },
    [survivorId, retiredId, runPreview],
  );

  useEffect(() => {
    refresh(choices);
    // Choices are sent with each change; a new pair starts from the defaults.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [survivorId, retiredId]);

  const choose = (next: MergeChoices) => {
    setChoices(next);
    refresh(next);
  };

  const data = preview.data;
  const docs = useMemo(() => {
    if (!data) return [] as string[];
    const left: Record<string, unknown> = {};
    const right: Record<string, unknown> = {};
    for (const field of data.fields) {
      left[field.field] = field.survivor;
      right[field.field] = field.retired;
    }
    return [...linksOf(type, left), ...linksOf(type, right)].map((link) => link.id);
  }, [data, type]);
  const { records } = useRecords(docs);
  const nameOf = (id: string) => {
    const linked = records.get(id);
    return linked ? documentTitle(linked.document) : null;
  };
  const describe = (field: string, value: unknown) => describeValue(field, value, nameOf) || '—';

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!data || !survivorId || !retiredId) return;
    const found = reasonProblem(reason, 'Explain why these records are the same.');
    setReasonError(found);
    if (found) {
      document.getElementById('merge-reason')?.focus();
      return;
    }
    if (!data.previewToken) return;
    setNotice(null);
    setProblem(null);
    merge.mutate(
      { survivorId, retiredId, choices, reason: reason.trim(), previewToken: data.previewToken },
      {
        onSuccess: (result) => {
          toast.show({ message: `The duplicate was merged into “${data.survivor.label}”.` });
          void navigate(recordPath(type, result.survivorId));
        },
        onError: (failure) => {
          if (isApiError(failure) && STALE_CODES.has(failure.code)) {
            setNotice(
              `${failure.message} The comparison was reloaded. Check it and merge again; your reason is kept.`,
            );
            refresh(choices);
            return;
          }
          const field = isApiError(failure)
            ? failure.fields.find((entry) => entry.field === 'reason')
            : undefined;
          if (field) setReasonError(field.message);
          else setProblem(isApiError(failure) ? failure.message : 'The records were not merged.');
        },
      },
    );
  };

  const firstTitle = documentTitle(first.document);
  return (
    <div className="page">
      <Link to={recordPath(type, first.id)} className="back-link">
        <ArrowLeft aria-hidden="true" />
        Back to {firstTitle}
      </Link>
      <PageTitle>Merge duplicates</PageTitle>
      <div className="page-heading">
        <p>
          Two published {typeLabel(type).toLowerCase()} records describe the same thing. One keeps
          its ID; the other’s ID resolves to it. This takes effect at once.
        </p>
      </div>

      <section className="stack" aria-labelledby="merge-pick-heading">
        <h2 id="merge-pick-heading">Records</h2>
        <VideoPicker
          id="merge-duplicate"
          type={type}
          label={`The duplicate ${singular}`}
          hint={`Search the published ${typeLabel(type).toLowerCase()} records and choose one explicitly.`}
          value={other}
          onChange={(chosen) => {
            setPicked(chosen);
            setChoices({});
            setNotice(null);
            preview.reset();
          }}
          exclude={[first.id]}
        />
        {other && (
          <div className="merge-sides">
            <SideCard
              title={keepFirst ? firstTitle : other.title}
              id={survivorId ?? ''}
              type={type}
              keep
              side={data?.survivor ?? null}
            />
            <SideCard
              title={keepFirst ? other.title : firstTitle}
              id={retiredId ?? ''}
              type={type}
              keep={false}
              side={data?.retired ?? null}
            />
          </div>
        )}
        {other && (
          <div className="row">
            <Button
              variant="secondary"
              icon={<ArrowLeftRight />}
              onClick={() => {
                setKeepFirst((value) => !value);
                setChoices({});
              }}
            >
              Keep the other record instead
            </Button>
          </div>
        )}
      </section>

      {other && preview.isPending && <LoadingState label="Comparing the records" rows={3} />}
      {other && preview.isError && (
        <Notice tone="danger">
          {isApiError(preview.error) ? preview.error.message : 'The comparison failed.'}
        </Notice>
      )}
      {notice && (
        <Notice tone="warning" title="The records changed">
          {notice}
        </Notice>
      )}

      {other && data && (
        <>
          {data.errors.length > 0 && (
            <Notice tone="danger" title="This merge cannot be applied now">
              <MergeMessages messages={data.errors} />
            </Notice>
          )}
          {data.warnings.length > 0 && (
            <Notice tone="warning" title="Check before you merge">
              <MergeMessages messages={data.warnings} />
            </Notice>
          )}

          <section className="stack" aria-labelledby="merge-fields-heading">
            <h2 id="merge-fields-heading">Compare and choose</h2>
            <FieldTable
              preview={data}
              choices={choices}
              onChoose={choose}
              describe={describe}
              singular={singular}
            />
          </section>

          <section className="archive-panel" aria-labelledby="merge-summary-heading">
            <h2 id="merge-summary-heading">What the merge does</h2>
            <ul className="merge-summary">
              {mergeSummary(data).map((line) => (
                <li key={line}>{line}</li>
              ))}
            </ul>
            {data.incoming.recordIds.length > 0 && (
              <IncomingRecords ids={data.incoming.recordIds} />
            )}
          </section>

          {data.unresolved.length > 0 && (
            <Notice tone="warning" title="Choices needed">
              <ul className="message-list">
                {data.unresolved.map((issue) => (
                  <li key={issue.field}>{issue.message}</li>
                ))}
              </ul>
            </Notice>
          )}

          <form className="stack merge-confirm" noValidate onSubmit={submit}>
            <TextArea
              id="merge-reason"
              label="Reason"
              hint="Recorded with the merge and in the audit log."
              rows={3}
              value={reason}
              onChange={(event) => {
                setReason(event.target.value);
                setReasonError(null);
              }}
              error={reasonError ?? undefined}
            />
            {problem && <Notice tone="danger">{problem}</Notice>}
            <div className="row">
              <Button
                type="submit"
                variant="danger"
                icon={<Combine />}
                loading={merge.isPending}
                disabled={!data.previewToken || preview.isPending}
              >
                Merge into “{data.survivor.label}”
              </Button>
              {!data.previewToken && (
                <span className="text-secondary">
                  Resolve the choices and problems above to merge.
                </span>
              )}
            </div>
          </form>
        </>
      )}

      <section className="stack" aria-labelledby="past-merges-heading">
        <h2 id="past-merges-heading">Past merges of {firstTitle}</h2>
        {merges.data && <ListCount total={merges.data.total} singular="merge" />}
        {merges.isPending ? (
          <LoadingState label="Loading past merges" rows={1} />
        ) : (merges.data?.items.length ?? 0) === 0 ? (
          <p className="text-secondary">No merges involve this record yet.</p>
        ) : (
          <div className="list-results">
            <ul className="merge-list">
              {merges.data?.items.map((entry) => (
                <li key={entry.id} className="merge-entry">
                  <span className="merge-entry-main">
                    <span>
                      {entry.retiredId} merged into{' '}
                      <Link to={recordPath(entry.type, entry.currentId)}>{entry.survivorId}</Link>{' '}
                      on {formatDateTime(entry.mergedAt)}
                      {entry.mergedBy && ` by ${creditedName(entry.mergedBy)}`}
                    </span>
                    <span className="text-meta archive-reason">{entry.reason}</span>
                  </span>
                </li>
              ))}
            </ul>
            <ScrollFooter list={merges} count={merges.data?.items.length ?? 0} />
          </div>
        )}
      </section>
    </div>
  );
}

function SideCard({
  title,
  id,
  type,
  keep,
  side,
}: {
  title: string;
  id: string;
  type: RecordType;
  keep: boolean;
  side: MergePreview['survivor'] | null;
}) {
  return (
    <div className={['merge-side', keep && 'merge-side-keep'].filter(Boolean).join(' ')}>
      <span>
        <Badge tone={keep ? 'accent' : 'danger'}>{keep ? 'Keep' : 'Duplicate, retired'}</Badge>
      </span>
      <Link to={recordPath(type, id)} target="_blank" rel="noopener">
        {title}
      </Link>
      <span className="text-meta">
        {id}
        {side && ` · Revision ${side.revision}`}
        {side && type === 'video' && ` · ${formatCount(side.versions, 'file version')}`}
      </span>
      {side?.locked && <Badge tone="warning">Locked by an open submission</Badge>}
    </div>
  );
}

/**
 * Refusals and warnings of the merge preview. A message about one record (a link between the two records, a record
 * locked by an open submission, a linked record the merge would make invalid) links to that record, so the reviewer
 * can open what has to change first.
 */
function MergeMessages({ messages }: { messages: readonly PreviewMessage[] }) {
  const { records } = useRecords(messages.flatMap((message) => (message.ref ? [message.ref] : [])));
  return (
    <ul className="message-list">
      {messages.map((message, index) => {
        const record = message.ref ? records.get(message.ref) : undefined;
        return (
          <li key={`${message.code}-${index}`}>
            {message.message}
            {record && (
              <>
                {' '}
                <Link to={recordPath(record.type, record.id)}>
                  Open {documentTitle(record.document)}
                </Link>
              </>
            )}
          </li>
        );
      })}
    </ul>
  );
}

function IncomingRecords({ ids }: { ids: readonly string[] }) {
  const { records } = useRecords(ids);
  return (
    <ul className="record-links">
      {ids.map((id) => {
        const linked = records.get(id);
        return (
          <li key={id}>
            {linked ? (
              <Link to={recordPath(linked.type, id)}>{documentTitle(linked.document)}</Link>
            ) : (
              id
            )}
          </li>
        );
      })}
    </ul>
  );
}

const STATUS_TEXT: Record<string, string> = {
  same: 'Same',
  survivor_only: 'Kept',
  retired_only: 'Only the duplicate',
  conflict: 'Different',
  combined: 'Combined',
  name: 'Different name',
};

function FieldTable({
  preview,
  choices,
  onChoose,
  describe,
  singular,
}: {
  preview: MergePreview;
  choices: MergeChoices;
  onChoose: (choices: MergeChoices) => void;
  describe: (field: string, value: unknown) => string;
  singular: string;
}) {
  const fields = preview.fields.filter(
    (field) => field.status !== 'same' || field.result != null || (field.dropped?.length ?? 0) > 0,
  );
  return (
    <table className="merge-table">
      <caption className="visually-hidden">Field by field comparison of the two records</caption>
      <thead>
        <tr>
          <th scope="col">Field</th>
          <th scope="col">Kept {singular}</th>
          <th scope="col">Duplicate</th>
          <th scope="col">Result</th>
        </tr>
      </thead>
      <tbody>
        {fields.map((field) => (
          <FieldRow
            key={field.field}
            field={field}
            choices={choices}
            onChoose={onChoose}
            describe={describe}
          />
        ))}
      </tbody>
    </table>
  );
}

function FieldRow({
  field,
  choices,
  onChoose,
  describe,
}: {
  field: MergeField;
  choices: MergeChoices;
  onChoose: (choices: MergeChoices) => void;
  describe: (field: string, value: unknown) => string;
}) {
  const label = fieldLabel(field.field);
  const side = fieldSide(field, choices);
  const choosable = field.status === 'conflict' || field.status === 'name';
  const name = `merge-${field.field}`;
  const cell = (which: MergeSide, value: unknown) =>
    choosable ? (
      <label className="merge-choice">
        <input
          type="radio"
          name={name}
          checked={side === which}
          onChange={() => onChoose(withFieldChoice(choices, field.field, which))}
          aria-label={`Keep ${which === 'survivor' ? 'the kept record’s' : 'the duplicate’s'} ${label.toLowerCase()}`}
        />
        <span>{describe(field.field, value)}</span>
      </label>
    ) : (
      <span>{describe(field.field, value)}</span>
    );
  return (
    <tr>
      <th scope="row">
        {label}
        <br />
        <span className="text-meta">{STATUS_TEXT[field.status] ?? field.status}</span>
        {field.choiceRequired && (
          <>
            <br />
            <Badge tone="warning">Choose one</Badge>
          </>
        )}
      </th>
      <td>{cell('survivor', field.survivor)}</td>
      <td>
        {cell('retired', field.retired)}
        {field.status === 'retired_only' && (
          <Checkbox
            label="Fill from the duplicate"
            checked={side !== 'survivor'}
            onChange={(event) =>
              onChoose(
                withFieldChoice(choices, field.field, event.target.checked ? null : 'survivor'),
              )
            }
          />
        )}
      </td>
      <td>
        <span>{describe(field.field, field.result)}</span>
        {field.status === 'name' && (
          <Checkbox
            label="Keep the other name as an alternative"
            checked={choices.keepOtherNameAsAlternative ?? true}
            onChange={(event) =>
              onChoose({ ...choices, keepOtherNameAsAlternative: event.target.checked })
            }
          />
        )}
        {(field.dropped?.length ?? 0) > 0 && (
          <span className="text-meta">
            {' '}
            A link between the two records would become a link to itself, so the merge is refused
            until it is removed.
          </span>
        )}
        {field.keepRequired && Array.isArray(field.result) && (
          <KeepItems field={field} choices={choices} onChoose={onChoose} describe={describe} />
        )}
      </td>
    </tr>
  );
}

/** Items to keep of a combined list over its limit: nothing is discarded without the reviewer's choice. */
function KeepItems({
  field,
  choices,
  onChoose,
  describe,
}: {
  field: MergeField;
  choices: MergeChoices;
  onChoose: (choices: MergeChoices) => void;
  describe: (field: string, value: unknown) => string;
}) {
  const items = (field.result as unknown[]).map((item) =>
    typeof item === 'string' ? item : JSON.stringify(item),
  );
  const kept = choices.keep?.[field.field] ?? items;
  return (
    <fieldset className="stack">
      <legend className="text-meta">
        Keep at most {field.maxItems ?? items.length} of {items.length}
      </legend>
      {items.map((item) => (
        <Checkbox
          key={item}
          label={describe(field.field, [item])}
          checked={kept.includes(item)}
          onChange={(event) => {
            const next = event.target.checked
              ? [...kept, item]
              : kept.filter((entry) => entry !== item);
            onChoose({ ...choices, keep: { ...(choices.keep ?? {}), [field.field]: next } });
          }}
        />
      ))}
    </fieldset>
  );
}
