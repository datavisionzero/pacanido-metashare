import { useState } from 'react';
import { Link } from 'react-router';
import {
  isApiError,
  useCatalogRequirements,
  usePreviewRequirements,
  useRecords,
  useUpdateRequirements,
  type CatalogRequirementSet,
  type CatalogRequirementsView,
  type DependentSet,
  type FieldError,
  type RecordType,
  type RequirementOption,
  type AffectedProposals,
  type RequirementsPreview,
} from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Button,
  Checkbox,
  ConfirmDialog,
  LoadingState,
  Notice,
  ServiceFailureState,
  useToast,
} from '../../../components';
import { formatCount } from '../../../lib/format';
import { RECORD_TYPES } from '../../../lib/profileForms';
import { documentTitle, fieldLabel, recordPath, reviewPath, typeLabel } from '../../../lib/records';
import { fieldSpec } from '../../../lib/recordSchema';
import { CatalogNav, PROFILE_PATH } from './CatalogNav';
import './CatalogAdmin.css';

/** Administration → Catalog → Requirements: additional required fields and relationships per record type. */
export function RequirementsPage() {
  useDocumentTitle('Catalog requirements');
  const view = useCatalogRequirements();
  let body;
  if (view.isPending) body = <LoadingState label="Loading the requirements" rows={6} />;
  else if (view.isError)
    body = (
      <ServiceFailureState
        headingLevel={2}
        error={view.error}
        onRetry={() => void view.refetch()}
        retrying={view.isFetching}
      />
    );
  else body = <RequirementsEditor key={JSON.stringify(view.data.requirements)} view={view.data} />;
  return (
    <div className="page catalog-admin-page">
      <div className="page-heading">
        <h1>Catalog requirements</h1>
      </div>
      <CatalogNav />
      {body}
    </div>
  );
}

/** A requirable field's name, with the profile's label when it has one. */
function optionLabel(type: RecordType, option: RequirementOption): string {
  const base = fieldSpec(type, option.field)?.label ?? fieldLabel(option.field);
  return option.label && option.label !== base ? `${option.label} (${base})` : base;
}

const SLOT_KINDS = new Set(['integer', 'boolean', 'externalid', 'code']);

/** Whether an option is a profile slot or coded field; unavailable ones are summarized instead of listed. */
function isProfileOption(option: RequirementOption): boolean {
  return SLOT_KINDS.has(option.kind) || /^custom(String|Integer|Boolean)\d+$/.test(option.field);
}

function selectionOf(view: CatalogRequirementsView): CatalogRequirementSet {
  const selection: CatalogRequirementSet = {};
  for (const type of RECORD_TYPES) {
    const fields = view.requirements[type];
    if (fields && fields.length > 0) selection[type] = [...fields];
  }
  return selection;
}

function sameSelection(a: CatalogRequirementSet, b: CatalogRequirementSet): boolean {
  return RECORD_TYPES.every(
    (type) => [...(a[type] ?? [])].sort().join(',') === [...(b[type] ?? [])].sort().join(','),
  );
}

/** Server errors such as `requirements.category[0]` mapped to the field they name. */
function errorsByField(
  errors: readonly FieldError[],
  selection: CatalogRequirementSet,
): { fields: Record<string, string>; other: string[] } {
  const fields: Record<string, string> = {};
  const other: string[] = [];
  for (const error of errors) {
    const match = /^(?:requirements\.)?([a-z]+)\[(\d+)\]$/.exec(error.field);
    const type = match?.[1] as RecordType | undefined;
    const field = type ? selection[type]?.[Number(match?.[2])] : undefined;
    if (type && field) fields[`${type}.${field}`] ??= error.message;
    else other.push(error.message);
  }
  return { fields, other };
}

function RequirementsEditor({ view }: { view: CatalogRequirementsView }) {
  const toast = useToast();
  const preview = usePreviewRequirements();
  const updateRequirements = useUpdateRequirements();
  const [selection, setSelection] = useState<CatalogRequirementSet>(() => selectionOf(view));
  const [result, setResult] = useState<{
    selection: CatalogRequirementSet;
    preview: RequirementsPreview;
  } | null>(null);
  const [confirming, setConfirming] = useState(false);
  const [refused, setRefused] = useState<readonly FieldError[]>([]);
  const [problem, setProblem] = useState<string | null>(null);

  const saved = selectionOf(view);
  const dirty = !sameSelection(selection, saved);
  const previewErrors =
    result && sameSelection(result.selection, selection) ? result.preview.errors : [];
  const { fields: fieldErrors, other } = errorsByField([...refused, ...previewErrors], selection);

  const toggle = (type: RecordType, field: string, on: boolean) => {
    setRefused([]);
    setSelection((current) => {
      const fields = (current[type] ?? []).filter((entry) => entry !== field);
      const nextFields = on ? [...fields, field] : fields;
      const others = Object.fromEntries(
        Object.entries(current).filter(([key]) => key !== type),
      ) as CatalogRequirementSet;
      return nextFields.length > 0 ? { ...others, [type]: nextFields } : others;
    });
  };

  const review = () => {
    setProblem(null);
    setRefused([]);
    const snapshot = selection;
    preview.mutate(snapshot, {
      onSuccess: (data) => {
        setResult({ selection: snapshot, preview: data });
        if (data.errors.length === 0) setConfirming(true);
      },
      onError: (failure) =>
        setProblem(isApiError(failure) ? failure.message : 'The preview failed. Try again.'),
    });
  };

  const store = () => {
    updateRequirements.mutate(selection, {
      onSuccess: () => {
        setConfirming(false);
        toast.show({ message: 'Requirements saved. Open proposals are checked again.' });
      },
      onError: (failure) => {
        setConfirming(false);
        if (isApiError(failure) && failure.fields.length > 0) {
          setRefused(failure.fields);
          return;
        }
        setProblem(isApiError(failure) ? failure.message : 'The requirements could not be saved.');
      },
    });
  };

  const current = result && sameSelection(result.selection, selection) ? result.preview : null;
  const incomplete = current?.incompletePublished ?? {};
  const openProposals = current?.openProposals ?? null;

  return (
    <div className="requirements-editor">
      <p className="text-secondary requirements-intro">
        By default a new video needs only a title and every other record only a name. Require more
        for new records here. Published records stay published and editable; an edit cannot remove a
        required value they already have. The downloadable profile never includes these
        requirements. Fields of the metadata profile must be enabled{' '}
        <Link to={PROFILE_PATH}>in the profile</Link> before they can be required.
      </p>
      {problem && (
        <Notice tone="danger" onDismiss={() => setProblem(null)}>
          {problem}
        </Notice>
      )}
      {other.length > 0 && (
        <Notice tone="danger" title="These requirements cannot be used">
          <ul className="message-list">
            {other.map((message, index) => (
              <li key={index}>{message}</li>
            ))}
          </ul>
        </Notice>
      )}
      <div className="requirements-grid">
        {view.types.map(({ recordType, fields }) => {
          const listed = fields.filter((option) => option.available || !isProfileOption(option));
          const hidden = fields.length - listed.length;
          const count = selection[recordType]?.length ?? 0;
          const affected = incomplete[recordType];
          return (
            <fieldset key={recordType} className="requirements-type">
              <legend>
                {typeLabel(recordType)}
                {count > 0 && <span className="text-meta"> · {count} required</span>}
              </legend>
              {listed.map((option) => {
                const key = `${recordType}.${option.field}`;
                const checked = selection[recordType]?.includes(option.field) ?? false;
                const error = fieldErrors[key];
                return (
                  <div
                    key={option.field}
                    className={error ? 'requirement field-invalid' : 'requirement'}
                  >
                    <Checkbox
                      label={optionLabel(recordType, option)}
                      checked={checked}
                      disabled={!option.available && !checked}
                      onChange={(event) => toggle(recordType, option.field, event.target.checked)}
                      description={
                        !option.available ? (option.unavailable ?? undefined) : undefined
                      }
                    />
                    {error && <p className="field-error">{error}</p>}
                  </div>
                );
              })}
              {hidden > 0 && (
                <p className="text-meta">
                  {formatCount(hidden, 'profile field')} not enabled in the profile.
                </p>
              )}
              {affected && affected.count > 0 && (
                <IncompleteRecords type={recordType} set={affected} />
              )}
            </fieldset>
          );
        })}
      </div>
      {openProposals && openProposals.count > 0 && <OpenProposals affected={openProposals} />}
      <div className="profile-actions">
        <Button variant="primary" onClick={review} loading={preview.isPending} disabled={!dirty}>
          Review and save
        </Button>
        <Button
          variant="quiet"
          onClick={() => {
            setSelection(saved);
            setResult(null);
            setRefused([]);
          }}
          disabled={!dirty}
        >
          Undo changes
        </Button>
        <span className="text-meta" aria-live="polite">
          {dirty ? 'Unsaved changes.' : 'Saved.'}
        </span>
      </div>
      <ConfirmDialog
        open={confirming}
        title="Save these requirements?"
        confirmLabel="Save requirements"
        tone="primary"
        pending={updateRequirements.isPending}
        onConfirm={store}
        onCancel={() => setConfirming(false)}
      >
        <ImpactSummary incomplete={incomplete} />
        <p>
          New records must meet them from now on. Open proposals are checked again; those that no
          longer pass wait for a reviewer’s decision.
        </p>
        {openProposals && openProposals.count > 0 && (
          <p>
            {openProposals.count === 1
              ? 'One open proposal no longer passes and goes'
              : `${openProposals.count.toLocaleString('en-US')} open proposals no longer pass and go`}{' '}
            to manual review.
          </p>
        )}
      </ConfirmDialog>
    </div>
  );
}

function ImpactSummary({ incomplete }: { incomplete: RequirementsPreview['incompletePublished'] }) {
  const entries = RECORD_TYPES.flatMap((type) => {
    const set = incomplete[type];
    return set && set.count > 0 ? [{ type, count: set.count }] : [];
  });
  if (entries.length === 0) return <p>No published record becomes incomplete.</p>;
  return (
    <>
      <p>These published records would be incomplete. They stay published and editable:</p>
      <ul className="message-list">
        {entries.map(({ type, count }) => (
          <li key={type}>
            {typeLabel(type)}: {formatCount(count, 'record')}
          </li>
        ))}
      </ul>
    </>
  );
}

/** Open submissions that newly fail a requirement, with links to their review pages. */
function OpenProposals({ affected }: { affected: AffectedProposals }) {
  const more = affected.count - affected.items.length;
  return (
    <section className="requirements-impact" aria-labelledby="requirements-open-proposals">
      <h2 id="requirements-open-proposals" className="requirements-impact-heading">
        Open proposals that would need a manual decision ({affected.count.toLocaleString('en-US')})
      </h2>
      <p className="text-secondary">
        They no longer meet the requirements. Saving keeps them open and sends them to manual
        review; their authors can still correct them.
      </p>
      <ul className="dependent-links">
        {affected.items.map((item) => (
          <li key={item.submissionId}>
            <Link to={reviewPath(item.submissionId)}>{item.title || 'Untitled proposal'}</Link>
          </li>
        ))}
        {more > 0 && <li className="text-meta">and {formatCount(more, 'more proposal')}</li>}
      </ul>
    </section>
  );
}

function IncompleteRecords({ type, set }: { type: RecordType; set: DependentSet }) {
  const shown = set.ids.slice(0, 5);
  const { records } = useRecords(shown);
  return (
    <div className="requirements-impact" role="status">
      <p>{formatCount(set.count, 'published record')} would be incomplete.</p>
      <ul className="dependent-links">
        {shown.map((id) => {
          const record = records.get(id);
          return (
            <li key={id}>
              <Link to={recordPath(record?.type ?? type, id)}>
                {record ? documentTitle(record.document) : id}
              </Link>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
