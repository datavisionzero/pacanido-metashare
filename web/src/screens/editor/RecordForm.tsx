import { useState, type ReactNode } from 'react';
import { ArrowDown, ArrowUp, PenLine, Plus, Trash2, X } from 'lucide-react';
import {
  useActiveProfile,
  useRecord,
  type ProposalItem,
  type ProposedVersionInput,
  type RecordType,
} from '../../api';
import {
  Badge,
  Button,
  FormField,
  HelpTip,
  IconButton,
  TextArea,
  TextField,
} from '../../components';
import { isOshash, normalizeOshash } from '../../lib/oshash';
import { itemTitle, moveCredit, orderCredits, setField } from '../../lib/proposal';
import { typeLabel } from '../../lib/records';
import {
  creditRoleLabel,
  editorGroupsFor,
  fieldLabel,
  formFor,
  isRequiredByShare,
  limitHint,
  profileFieldsOf,
} from '../../lib/profileForms';
import {
  CREDIT_ROLES,
  MAX_ALTERNATIVES,
  creditsValue,
  fieldsOf,
  groupLabel,
  listValue,
  primaryField,
  roleLabel,
  textValue,
  type CreditRole,
  type FieldGroup,
  type FieldSpec,
} from '../../lib/recordSchema';
import { LinkPicker, type ProposedOption } from './LinkPicker';
import { ProfileFieldControl } from './ProfileFields';
import { fieldId, sectionId } from './fieldIds';
import { LocalFileHash } from '../identify/LocalFileHash';
import { RemovedVersions } from './RemovedVersions';
import { ArtworkSection } from './ArtworkSection';
import type { NameOf } from './useProposalNames';
import { useFieldNotes } from '../contributions/notePlacement';
import { FieldNotes, ItemNotes, RecordNotes } from '../contributions/TargetNotes';
import { VERSION_FIELDS, creditKey, shownByControl, shownByVersions } from './itemNotes';
import { imageFieldsOf, imagesOf } from '../../lib/artwork';
import { useShare } from '../../app/useSession';

export interface RecordFormProps {
  item: ProposalItem;
  /** Every record of the proposal, so new records can be linked before they are published. */
  items: readonly ProposalItem[];
  onChange: (item: ProposalItem) => void;
  /** Field errors by field name. */
  errors: Readonly<Record<string, string>>;
  nameOf: NameOf;
  onRemember: (id: string, name: string, type: RecordType) => void;
  /** Proposes a missing record of `type`, then links it with `attach`. */
  onPropose?: (type: RecordType, text: string, attach: (ref: string) => void) => void;
  /** Opens a linked record for editing within the same proposal. */
  onEditLinked?: (id: string, type: RecordType) => void;
  /** Show field groups as sections with headings, for the main editor. */
  sections?: boolean;
  /** Limit the form to these groups, for the short form of a linked record. */
  groups?: readonly FieldGroup[];
  headingLevel?: 2 | 3;
  /**
   * Show only the name, with every other field under a collapsed More details, for proposing a new
   * linked record in a dialog (decision record 0026 #11). It opens by itself while a hidden field is
   * required, holds a value, or has an error.
   */
  moreDetails?: boolean;
}

/** The fields of one record of any type, grouped by purpose. */
export function RecordForm({
  item,
  items,
  onChange,
  errors,
  nameOf,
  onRemember,
  onPropose,
  onEditLinked,
  sections = false,
  groups,
  headingLevel = 2,
  moreDetails = false,
}: RecordFormProps) {
  const Heading = `h${headingLevel}` as const;
  const [moreOpen, setMoreOpen] = useState(false);
  const notes = useFieldNotes();
  const share = useShare();
  const profile = useActiveProfile().data;
  const profileFields = profileFieldsOf(formFor(profile, item.type));
  const shown = editorGroupsFor(profile, item.type).filter(
    (group) => !groups || groups.includes(group),
  );
  const setDocumentField = (field: string, value: unknown) =>
    onChange({ ...item, document: setField(item.type, item.document, field, value) });

  const renderField = (spec: FieldSpec) => {
    // The share's additional requirements and the profile's labels shape the form; the server enforces both.
    const field: FieldSpec = {
      ...spec,
      label: fieldLabel(profile, item.type, spec),
      required: spec.required || isRequiredByShare(profile, item.type, spec.name),
    };
    const noted = notes?.comments.some(
      (comment) => comment.target?.ref === item.ref && comment.target.field === field.name,
    );
    return noted ? (
      <div key={field.name} className="field-with-notes">
        {renderControl(field)}
        <FieldNotes
          recordRef={item.ref}
          field={field.name}
          placed={(target, key) => shownByControl(item, target, key)}
        />
      </div>
    ) : (
      renderControl(field)
    );
  };
  const renderControl = (field: FieldSpec) => (
    <FieldControl
      key={field.name}
      field={field}
      roleLabel={(role) => creditRoleLabel(profile, role, roleLabel(role))}
      item={item}
      items={items}
      error={errors[field.name]}
      onValue={(value) => setDocumentField(field.name, value)}
      onField={setDocumentField}
      nameOf={nameOf}
      onRemember={onRemember}
      onPropose={onPropose}
      onEditLinked={onEditLinked}
    />
  );

  const primary = primaryField(item.type);
  const primarySpec = moreDetails
    ? fieldsOf(item.type).find((field) => field.name === primary)
    : undefined;
  const body = shown.map((group) => {
    const fields = fieldsOf(item.type).filter(
      (field) => field.group === group && field !== primarySpec,
    );
    const content =
      group === 'profile'
        ? profileFields.map((field) => (
            <ProfileFieldControl
              key={field.field}
              field={field}
              item={item}
              error={errors[field.field]}
              onValue={(value) => setDocumentField(field.field, value)}
            />
          ))
        : null;
    if (!sections)
      return (
        <div key={group} className="record-form-group">
          {content ?? fields.map(renderField)}
        </div>
      );
    return (
      <section
        key={group}
        id={sectionId(item.ref, group)}
        className="editor-section"
        aria-labelledby={`${sectionId(item.ref, group)}-h`}
        tabIndex={-1}
      >
        <Heading id={`${sectionId(item.ref, group)}-h`}>{groupLabel(item.type, group)}</Heading>
        {group === 'profile' && (
          <p className="text-secondary editor-tip">
            Fields this share defines, such as IDs in other databases. Enter IDs exactly as the
            other system shows them.
          </p>
        )}
        {content ??
          (group === 'basics' ? (
            <BasicsLayout fields={fields} render={renderField} />
          ) : (
            fields.map(renderField)
          ))}
      </section>
    );
  });

  // Comments on the record itself and on fields no part of the form shows. The artwork and file versions parts show
  // the comments on their own fields.
  const basics = !groups || groups.includes('basics');
  const artworkShown =
    basics &&
    imageFieldsOf(item.type).length > 0 &&
    (share.artworkEnabled || imagesOf(item.type, item.document).length > 0);
  const shownFields = [
    ...shown.flatMap((group) =>
      group === 'profile'
        ? profileFields.map((field) => field.field)
        : fieldsOf(item.type)
            .filter((field) => field.group === group)
            .map((field) => field.name),
    ),
    ...(artworkShown ? imageFieldsOf(item.type).map((field) => field.name) : []),
    ...(basics && item.type === 'video' ? VERSION_FIELDS : []),
  ];

  const details = (
    <>
      {body}
      {item.type === 'video' && (!groups || groups.includes('basics')) && (
        <VersionsSection
          item={item}
          onChange={onChange}
          errors={errors}
          sections={sections}
          Heading={Heading}
        />
      )}
      {(!groups || groups.includes('basics')) && (
        <ArtworkSection
          item={item}
          onChange={onChange}
          errors={errors}
          sections={sections}
          Heading={Heading}
        />
      )}
    </>
  );

  if (primarySpec) {
    const hidden = shownFields.filter((name) => name !== primary);
    const needsOpen = hidden.some(
      (name) =>
        Boolean(errors[name]) ||
        isRequiredByShare(profile, item.type, name) ||
        fieldsOf(item.type).some((field) => field.name === name && field.required) ||
        hasValue(item.document[name]),
    );
    return (
      <div className="record-form">
        {notes && <RecordNotes recordRef={item.ref} shownFields={shownFields} />}
        {renderField(primarySpec)}
        <details
          className="record-form-more"
          open={moreOpen || needsOpen}
          onToggle={(event) => setMoreOpen(event.currentTarget.open)}
        >
          <summary>More details</summary>
          <div className="record-form">{details}</div>
        </details>
      </div>
    );
  }

  return (
    <div className="record-form">
      {notes && <RecordNotes recordRef={item.ref} shownFields={shownFields} />}
      {details}
    </div>
  );
}

/** Whether a document value holds anything a member entered. */
function hasValue(value: unknown): boolean {
  if (value === null || value === undefined || value === '') return false;
  if (Array.isArray(value)) return value.length > 0;
  if (typeof value === 'object') return Object.keys(value).length > 0;
  return true;
}

/** Puts the two dates of a video side by side. */
function BasicsLayout({
  fields,
  render,
}: {
  fields: readonly FieldSpec[];
  render: (field: FieldSpec) => ReactNode;
}) {
  const dates = fields.filter((field) => field.kind === 'date');
  const others = fields.filter((field) => field.kind !== 'date');
  const [first, ...rest] = others;
  return (
    <>
      {first && render(first)}
      {dates.length > 0 && <div className="editor-dates">{dates.map(render)}</div>}
      {rest.map(render)}
    </>
  );
}

const REQUIRED_HINT = 'Required by this share for new records.';

/** The hints of a field: its own, a character count near the limit, and the share's requirement. */
function hintsOf(field: FieldSpec, text?: string): string | undefined {
  const hints = [
    field.hint,
    text === undefined ? undefined : limitHint(text, field.maxLength),
    field.required && field.kind !== 'name' ? REQUIRED_HINT : undefined,
  ].filter(Boolean);
  return hints.length > 0 ? hints.join(' ') : undefined;
}

interface FieldControlProps {
  field: FieldSpec;
  roleLabel: (role: CreditRole) => string;
  item: ProposalItem;
  items: readonly ProposalItem[];
  error?: string | undefined;
  onValue: (value: unknown) => void;
  /** Sets another field of the same record, for actions that change two fields at once. */
  onField?: (field: string, value: unknown) => void;
  nameOf: NameOf;
  onRemember: (id: string, name: string, type: RecordType) => void;
  onPropose?: (type: RecordType, text: string, attach: (ref: string) => void) => void;
  onEditLinked?: (id: string, type: RecordType) => void;
}

function FieldControl(props: FieldControlProps) {
  const { field, item, error, onValue } = props;
  const id = fieldId(item.ref, field.name);
  switch (field.kind) {
    case 'name': {
      const text = textValue(item.document, field.name);
      const control = (
        <TextField
          id={id}
          label={field.label}
          hint={hintsOf(field, text)}
          value={text}
          onChange={(event) => onValue(event.target.value)}
          error={error}
          autoComplete="off"
          required
        />
      );
      const alternatives = alternativesField(item.type);
      return item.action === 'edit' && alternatives && props.onField ? (
        <div className="stack">
          {control}
          <KeepPreviousName
            item={item}
            field={field.name}
            alternatives={alternatives}
            onField={props.onField}
          />
        </div>
      ) : (
        control
      );
    }
    case 'text': {
      const text = textValue(item.document, field.name);
      return (
        <TextArea
          id={id}
          label={field.label}
          optional={!field.required}
          hint={hintsOf(field, text)}
          rows={4}
          value={text}
          onChange={(event) => onValue(event.target.value)}
          error={error}
        />
      );
    }
    case 'line': {
      const text = textValue(item.document, field.name);
      return (
        <TextField
          id={id}
          label={field.label}
          optional={!field.required}
          hint={hintsOf(field, text)}
          value={text}
          onChange={(event) => onValue(event.target.value)}
          error={error}
          autoComplete="off"
        />
      );
    }
    case 'date':
      return (
        <TextField
          id={id}
          label={field.label}
          optional={!field.required}
          hint={hintsOf(field)}
          type="date"
          value={textValue(item.document, field.name)}
          onChange={(event) => onValue(event.target.value)}
          error={error}
        />
      );
    case 'url': {
      const text = textValue(item.document, field.name);
      return (
        <TextField
          id={id}
          label={field.label}
          optional={!field.required}
          type="url"
          inputMode="url"
          hint={hintsOf(field, text)}
          value={text}
          onChange={(event) => onValue(event.target.value)}
          error={error}
          autoComplete="off"
        />
      );
    }
    case 'nameList':
      return <NameListField {...props} id={id} />;
    case 'reference':
    case 'referenceList':
      return <ReferenceField {...props} id={id} />;
    case 'credits':
      return <CreditsField {...props} id={id} />;
  }
}

/** The alternative names field of a type, if it has one. */
function alternativesField(type: RecordType): 'alternativeTitles' | 'alternativeNames' | null {
  if (type === 'video') return 'alternativeTitles';
  return type === 'person' || type === 'studio' ? 'alternativeNames' : null;
}

/**
 * After a change of the primary name of a published record, offers to keep the published name as an alternative,
 * so search still finds the record by it (vision: field validation and duplicate prevention).
 */
function KeepPreviousName({
  item,
  field,
  alternatives,
  onField,
}: {
  item: ProposalItem;
  field: string;
  alternatives: 'alternativeTitles' | 'alternativeNames';
  onField: (field: string, value: unknown) => void;
}) {
  const published = useRecord(item.ref).data;
  const previous = published ? textValue(published.document, field).trim() : '';
  const current = textValue(item.document, field).trim();
  const kept = listValue(item.document, alternatives);
  const caseKey = (value: string) => value.trim().toLocaleLowerCase();
  if (
    !previous ||
    caseKey(previous) === caseKey(current) ||
    kept.some((value) => caseKey(value) === caseKey(previous)) ||
    kept.length >= MAX_ALTERNATIVES
  ) {
    return null;
  }
  const noun = alternatives === 'alternativeTitles' ? 'alternative title' : 'alternative name';
  return (
    <div className="row">
      <Button
        size="small"
        variant="quiet"
        icon={<Plus />}
        onClick={() => onField(alternatives, [...kept, previous])}
      >
        Keep “{previous}” as an {noun}
      </Button>
    </div>
  );
}

function NameListField({ field, item, error, onValue, id }: FieldControlProps & { id: string }) {
  const values = Array.isArray(item.document[field.name])
    ? (item.document[field.name] as unknown[]).map((value) =>
        typeof value === 'string' ? value : '',
      )
    : [];
  const singular = field.name === 'alternativeTitles' ? 'alternative title' : 'alternative name';
  const full = values.length >= (field.maxItems ?? MAX_ALTERNATIVES);
  return (
    <FormField
      id={id}
      label={field.label}
      optional={!field.required}
      hint={hintsOf(field)}
      error={error}
    >
      <div className="name-list">
        {values.length === 0 && (
          <p className="text-meta" id={id} tabIndex={-1}>
            None yet.
          </p>
        )}
        {values.map((value, index) => (
          <div className="name-list-row" key={index}>
            <input
              id={index === 0 ? id : undefined}
              className="input"
              aria-label={`${field.label} ${index + 1}`}
              value={value}
              autoComplete="off"
              onChange={(event) =>
                onValue(
                  values.map((entry, position) =>
                    position === index ? event.target.value : entry,
                  ),
                )
              }
            />
            <IconButton
              label={`Remove ${value || `${singular} ${index + 1}`}`}
              icon={<X />}
              size="small"
              onClick={() => onValue(values.filter((_, position) => position !== index))}
            />
          </div>
        ))}
        <div className="row">
          <Button
            size="small"
            variant="quiet"
            icon={<Plus />}
            disabled={full}
            onClick={() => onValue([...values, ''])}
          >
            Add {singular}
          </Button>
          <span className="text-meta" aria-live="polite">
            {values.length} of {field.maxItems ?? MAX_ALTERNATIVES}
            {full && ' · the limit is reached'}
          </span>
        </div>
      </div>
    </FormField>
  );
}

/** The records of `type` proposed in the same proposal, as link choices. */
function proposedOf(
  items: readonly ProposalItem[],
  type: RecordType,
  self: string,
): ProposedOption[] {
  return items
    .filter((entry) => entry.type === type && entry.ref !== self)
    .map((entry) => ({ ref: entry.ref, name: itemTitle(entry) || 'Untitled' }));
}

interface LinkedChipProps {
  id: string;
  type: RecordType;
  nameOf: NameOf;
  onRemove: () => void;
  onEditLinked?: (id: string, type: RecordType) => void;
  children?: ReactNode;
  /** Comments on this linked record or credit. */
  notes?: ReactNode;
}

/** One linked record with its state in the proposal and its actions. */
function LinkedChip({
  id,
  type,
  nameOf,
  onRemove,
  onEditLinked,
  children,
  notes,
}: LinkedChipProps) {
  const known = nameOf(id);
  const name = known?.name ?? 'Loading…';
  return (
    <li className="linked-chip">
      <span className="linked-chip-name">{name}</span>
      {known?.inProposal === 'new' && <Badge tone="accent">New</Badge>}
      {known?.inProposal === 'edit' && <Badge tone="warning">Edited</Badge>}
      {known?.inProposal === 'reactivate' && <Badge tone="success">Reactivated</Badge>}
      <span className="linked-chip-actions">
        {children}
        {onEditLinked && (
          <IconButton
            label={known?.inProposal ? `Edit details of ${name}` : `Edit ${name} in this proposal`}
            icon={<PenLine />}
            size="small"
            onClick={() => onEditLinked(id, type)}
          />
        )}
        <IconButton label={`Remove ${name}`} icon={<X />} size="small" onClick={onRemove} />
      </span>
      {notes && <div className="linked-chip-notes">{notes}</div>}
    </li>
  );
}

function ReferenceField({
  field,
  item,
  items,
  error,
  onValue,
  nameOf,
  onRemember,
  onPropose,
  onEditLinked,
  id,
}: FieldControlProps & { id: string }) {
  const target = field.target ?? 'video';
  const single = field.kind === 'reference';
  const values = single
    ? textValue(item.document, field.name)
      ? [textValue(item.document, field.name)]
      : []
    : listValue(item.document, field.name);
  const singular = typeLabel(target).toLowerCase();
  const add = (linked: string) => onValue(single ? linked : [...values, linked]);
  return (
    <FormField
      id={id}
      label={field.label}
      optional={!field.required}
      hint={hintsOf(field)}
      error={error}
    >
      <div className="reference-field">
        {values.length > 0 && (
          <ul className="linked-list" aria-label={field.label}>
            {values.map((value) => (
              <LinkedChip
                key={value}
                id={value}
                type={target}
                nameOf={nameOf}
                onEditLinked={onEditLinked}
                onRemove={() => onValue(single ? '' : values.filter((entry) => entry !== value))}
                notes={
                  single ? undefined : (
                    <ItemNotes
                      recordRef={item.ref}
                      field={field.name}
                      matches={(key) => key === value}
                    />
                  )
                }
              />
            ))}
          </ul>
        )}
        {(!single || values.length === 0) && (
          <LinkPicker
            id={id}
            label={single ? `Choose a ${singular}` : `Add a ${singular}`}
            type={target}
            proposed={proposedOf(items, target, item.ref)}
            exclude={[...values, item.ref]}
            onSelect={(linked, name) => {
              onRemember(linked, name, target);
              add(linked);
            }}
            onPropose={onPropose ? (text) => onPropose(target, text, add) : undefined}
          />
        )}
      </div>
    </FormField>
  );
}

function CreditsField({
  field,
  roleLabel,
  item,
  items,
  error,
  onValue,
  nameOf,
  onRemember,
  onPropose,
  onEditLinked,
  id,
}: FieldControlProps & { id: string }) {
  const credits = creditsValue(item.document);
  const addCredit = (role: CreditRole) => (personId: string) => {
    if (credits.some((credit) => credit.personId === personId && credit.role === role)) return;
    onValue(orderCredits([...credits, { personId, role }]));
  };
  return (
    <FormField
      id={id}
      label={field.label}
      optional={!field.required}
      hint={hintsOf(field)}
      error={error}
    >
      <div className="credits-field">
        {CREDIT_ROLES.map((role) => {
          const ofRole = credits.filter((credit) => credit.role === role);
          return (
            <div key={role} className="credit-role">
              <h4 className="credit-role-heading">{roleLabel(role)}</h4>
              {ofRole.length > 0 && (
                <ol className="linked-list" aria-label={roleLabel(role)}>
                  {ofRole.map((credit, index) => {
                    const name = nameOf(credit.personId)?.name ?? 'this person';
                    return (
                      <LinkedChip
                        key={credit.personId}
                        id={credit.personId}
                        type="person"
                        nameOf={nameOf}
                        onEditLinked={onEditLinked}
                        notes={
                          <ItemNotes
                            recordRef={item.ref}
                            field={field.name}
                            matches={(key) => key === creditKey(credit)}
                          />
                        }
                        onRemove={() =>
                          onValue(
                            credits.filter(
                              (entry) =>
                                !(entry.personId === credit.personId && entry.role === role),
                            ),
                          )
                        }
                      >
                        <IconButton
                          label={`Move ${name} up`}
                          icon={<ArrowUp />}
                          size="small"
                          disabled={index === 0}
                          onClick={() => onValue(moveCredit(credits, role, index, -1))}
                        />
                        <IconButton
                          label={`Move ${name} down`}
                          icon={<ArrowDown />}
                          size="small"
                          disabled={index === ofRole.length - 1}
                          onClick={() => onValue(moveCredit(credits, role, index, 1))}
                        />
                      </LinkedChip>
                    );
                  })}
                </ol>
              )}
              <LinkPicker
                id={role === 'Actor' ? id : `${id}-${role}`}
                label={`Add a person as ${role === 'Actor' ? 'an actor' : 'a director'}`}
                type="person"
                proposed={proposedOf(items, 'person', item.ref)}
                exclude={ofRole.map((credit) => credit.personId)}
                onSelect={(personId, name) => {
                  onRemember(personId, name, 'person');
                  addCredit(role)(personId);
                }}
                onPropose={
                  onPropose ? (text) => onPropose('person', text, addCredit(role)) : undefined
                }
              />
            </div>
          );
        })}
      </div>
    </FormField>
  );
}

const VERSION_NUMBERS = [
  ['fileSize', 'File size in bytes'],
  ['width', 'Width in pixels'],
  ['height', 'Height in pixels'],
  ['durationSeconds', 'Duration in seconds'],
] as const;

/** Optional file versions proposed with a video. Each needs exactly one OSHash. */
function VersionsSection({
  item,
  onChange,
  errors,
  sections,
  Heading,
}: {
  item: ProposalItem;
  onChange: (item: ProposalItem) => void;
  errors: Readonly<Record<string, string>>;
  sections: boolean;
  Heading: 'h2' | 'h3';
}) {
  const versions = item.versions ?? [];
  const published = useRecord(item.ref).data?.versions ?? [];
  const setVersions = (next: ProposedVersionInput[]) => {
    const updated: ProposalItem = { ...item };
    if (next.length > 0) updated.versions = next;
    else delete updated.versions;
    onChange(updated);
  };
  const update = (index: number, patch: Partial<ProposedVersionInput>) =>
    setVersions(
      versions.map((version, position) => {
        if (position !== index) return version;
        return Object.fromEntries(
          Object.entries({ ...version, ...patch } as Record<string, unknown>).filter(
            ([, value]) => value !== undefined && value !== '',
          ),
        ) as unknown as ProposedVersionInput;
      }),
    );
  const content = (
    <>
      <p className="text-secondary editor-tip">
        Optional. Add a version for each file you have. The file stays on your device; only its
        OSHash is sent.
      </p>
      <FieldNotes
        recordRef={item.ref}
        field={VERSION_FIELDS}
        placed={(field, key) => shownByVersions(item, published, field, key)}
      />
      <RemovedVersions item={item} onChange={onChange} error={errors.removedVersions} />
      {versions.map((version, index) => {
        const hashId = fieldId(item.ref, `versions-${index}-oshash`);
        const hashError =
          errors[`versions[${index}].oshash`] ??
          (version.oshash && !isOshash(version.oshash)
            ? 'An OSHash has exactly 16 characters from 0–9 and a–f.'
            : undefined);
        return (
          <fieldset key={index} className="version-row">
            <legend>File version {index + 1}</legend>
            {version.oshash && (
              <ItemNotes
                recordRef={item.ref}
                field="versions"
                matches={(key) => key === version.oshash}
              />
            )}
            <TextField
              id={hashId}
              label="OSHash"
              value={version.oshash}
              onChange={(event) => update(index, { oshash: normalizeOshash(event.target.value) })}
              error={hashError}
              className="version-hash"
              autoComplete="off"
              spellCheck={false}
            />
            <LocalFileHash
              onResult={({ oshash, details }) =>
                update(index, {
                  oshash,
                  fileSize: details.fileSize,
                  width: details.width,
                  height: details.height,
                  durationSeconds: details.durationSeconds,
                })
              }
            />
            <TextField
              id={fieldId(item.ref, `versions-${index}-label`)}
              label="Label"
              optional
              value={version.label ?? ''}
              onChange={(event) => update(index, { label: event.target.value })}
              error={errors[`versions[${index}].label`]}
            />
            <div className="version-numbers">
              {VERSION_NUMBERS.map(([key, label]) => (
                <TextField
                  key={key}
                  id={fieldId(item.ref, `versions-${index}-${key}`)}
                  label={label}
                  optional
                  inputMode="numeric"
                  value={version[key]?.toString() ?? ''}
                  error={errors[`versions[${index}].${key}`]}
                  onChange={(event) => {
                    const raw = event.target.value.trim();
                    if (raw !== '' && !Number.isFinite(Number(raw))) return;
                    update(index, { [key]: raw === '' ? undefined : Number(raw) });
                  }}
                />
              ))}
            </div>
            <div>
              <Button
                size="small"
                variant="quiet"
                icon={<Trash2 />}
                onClick={() => setVersions(versions.filter((_, position) => position !== index))}
              >
                Remove file version {index + 1}
              </Button>
            </div>
          </fieldset>
        );
      })}
      <div>
        <Button
          size="small"
          variant="secondary"
          icon={<Plus />}
          onClick={() => setVersions([...versions, { oshash: '' }])}
        >
          Add a file version
        </Button>
      </div>
    </>
  );
  if (!sections) return <div className="record-form-group">{content}</div>;
  const group = 'versions';
  return (
    <section
      id={sectionId(item.ref, group)}
      className="editor-section"
      aria-labelledby={`${sectionId(item.ref, group)}-h`}
      tabIndex={-1}
    >
      <div className="row">
        <Heading id={`${sectionId(item.ref, group)}-h`}>File versions</Heading>
        <HelpTip label="File versions">
          Each file of this video is a version. Two files of different resolutions, such as a 1080p
          and a 2160p encode, belong to the same video as separate versions. Each version is
          identified by its OSHash, a fingerprint calculated from the file.
        </HelpTip>
      </div>
      {content}
    </section>
  );
}
