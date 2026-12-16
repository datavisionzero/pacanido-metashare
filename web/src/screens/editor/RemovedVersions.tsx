import { useState } from 'react';
import { PenLine, Undo2 } from 'lucide-react';
import type { FileVersion, ProposalItem } from '../../api';
import { useRecord } from '../../api';
import { Button, Checkbox, HelpTip, Notice, TextField } from '../../components';
import { formatCount } from '../../lib/format';
import { technicalDetails } from '../../lib/records';
import {
  correctedValues,
  correctionOf,
  correctionProblems,
  withCorrection,
  withoutCorrection,
  type VersionDetailField,
  type VersionDetails,
} from '../../lib/versionCorrections';
import { correctionFieldId, fieldId } from './fieldIds';
import { ItemNotes } from '../contributions/TargetNotes';
import { VERSION_FIELDS, isAboutPublishedVersion } from './itemNotes';
import { withRemovedVersion } from './versionRemoval';

const NUMBER_FIELDS = [
  ['fileSize', 'File size in bytes'],
  ['width', 'Width in pixels'],
  ['height', 'Height in pixels'],
  ['durationSeconds', 'Duration in seconds'],
] as const;

/**
 * The published file versions of an edited video. The edit can delete a version, for example when its OSHash belongs
 * to another film, or correct its label and technical details. Both follow the review policy; removing the last valid
 * version archives the video and always needs a Moderator's or Administrator's decision. The preview states the final
 * consequence.
 */
export function RemovedVersions({
  item,
  onChange,
  error,
}: {
  item: ProposalItem;
  onChange: (item: ProposalItem) => void;
  error?: string;
}) {
  const record = useRecord(item.ref);
  const published = record.data?.versions ?? [];
  if (item.action !== 'edit' || item.type !== 'video' || published.length === 0) return null;
  const removed = new Set(item.removedVersions ?? []);
  const remaining = published.filter((version) => !removed.has(version.id)).length;
  const added = (item.versions ?? []).length;

  return (
    <fieldset
      className="removed-versions fieldset"
      aria-describedby="removed-versions-hint"
      id={fieldId(item.ref, 'versionCorrections')}
      tabIndex={-1}
    >
      <legend className="field-label">
        Published versions{' '}
        <HelpTip label="Correcting a version">
          Correct details changes only the label, file size, resolution, and duration of the
          version. Its OSHash, the member who supplied it, and its confirmations stay as they are.
          Corrections are reviewed like other edits.
        </HelpTip>
      </legend>
      <p className="field-hint" id="removed-versions-hint">
        Correct a version’s label or technical details, or delete it from this video, for example
        when its OSHash belongs to another film. To report a wrong match without editing, use Report
        incorrect match on the video page.
      </p>
      <ul className="published-versions">
        {published.map((version, index) => (
          <PublishedVersionRow
            key={version.id}
            item={item}
            version={version}
            name={version.label?.trim() || `Version ${index + 1}`}
            removed={removed.has(version.id)}
            onChange={onChange}
          />
        ))}
      </ul>
      {error && <p className="field-error">{error}</p>}
      {removed.size > 0 && remaining === 0 && added === 0 && (
        <Notice tone="warning" title="This removes the video’s last valid version">
          When the change is published, the video is archived and leaves the catalog. A Moderator or
          Administrator must decide it. Add a replacement version above to keep the video published.
        </Notice>
      )}
    </fieldset>
  );
}

function numberText(value: number | null | undefined): string {
  return value === null || value === undefined ? '' : value.toString();
}

function PublishedVersionRow({
  item,
  version,
  name,
  removed,
  onChange,
}: {
  item: ProposalItem;
  version: FileVersion;
  name: string;
  removed: boolean;
  onChange: (item: ProposalItem) => void;
}) {
  const correction = correctionOf(item, version.id);
  const [open, setOpen] = useState(() => correction !== undefined);
  // What the member typed, so "12." or an emptied field keeps its text while the value it stands for is unchanged.
  const [typed, setTyped] = useState<Partial<Record<VersionDetailField, string>>>({});
  const details = technicalDetails(version);
  const values = correctedValues(version, correction);
  const problems = correction ? correctionProblems(correction) : {};
  const showing = open && !removed;

  const update = (patch: VersionDetails) =>
    onChange(withCorrection(item, version, { ...values, ...patch }));

  const shown = (field: (typeof NUMBER_FIELDS)[number][0]) => {
    const raw = typed[field];
    const value = values[field];
    if (raw !== undefined && (raw.trim() === '' ? value === null : Number(raw) === value)) {
      return raw;
    }
    return numberText(value);
  };

  return (
    <li className="published-version" aria-label={name}>
      <div className="published-version-head">
        <div className="published-version-summary">
          <strong>{name}</strong>
          <span className="text-meta">
            <code className="hash">{version.oshash}</code>
            {details.length > 0 && ` · ${details.join(' · ')}`}
            {` · ${formatCount(version.confirmations, 'confirmation')}`}
          </span>
          {correction && !removed && <span className="badge badge-warning">Corrected</span>}
        </div>
        <div className="published-version-actions">
          {!showing && (
            <Button
              size="small"
              variant="secondary"
              icon={<PenLine />}
              onClick={() => setOpen(true)}
              disabled={removed}
              aria-label={`Correct details of ${name}`}
            >
              Correct details
            </Button>
          )}
          <Checkbox
            label={`Delete ${name}`}
            checked={removed}
            onChange={(event) =>
              onChange(withRemovedVersion(item, version.id, event.target.checked))
            }
          />
        </div>
      </div>
      <ItemNotes
        recordRef={item.ref}
        field={VERSION_FIELDS}
        matches={(key, field) => isAboutPublishedVersion(version, key, field)}
      />
      {showing && (
        <fieldset className="version-row version-correction">
          <legend>Correct details of {name}</legend>
          <p className="text-secondary">
            The OSHash, who supplied it, and its confirmations stay unchanged. Empty a field to
            remove its value.
          </p>
          <TextField
            id={correctionFieldId(item.ref, version.id, 'label')}
            label="Label"
            optional
            value={values.label ?? ''}
            onChange={(event) => update({ label: event.target.value })}
            error={problems.label}
          />
          <div className="version-numbers">
            {NUMBER_FIELDS.map(([key, label]) => (
              <TextField
                key={key}
                id={correctionFieldId(item.ref, version.id, key)}
                label={label}
                optional
                inputMode="numeric"
                value={shown(key)}
                error={problems[key]}
                onChange={(event) => {
                  const raw = event.target.value;
                  setTyped((current) => ({ ...current, [key]: raw }));
                  const trimmed = raw.trim();
                  if (trimmed !== '' && !Number.isFinite(Number(trimmed))) return;
                  update({ [key]: trimmed === '' ? null : Number(trimmed) });
                }}
              />
            ))}
          </div>
          <div className="row">
            <Button
              size="small"
              variant="quiet"
              icon={<Undo2 />}
              onClick={() => {
                setTyped({});
                setOpen(false);
                onChange(withoutCorrection(item, version.id));
              }}
            >
              {correction ? 'Undo correction' : 'Close'}
            </Button>
          </div>
        </fieldset>
      )}
    </li>
  );
}
