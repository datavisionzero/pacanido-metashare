import { Link } from 'react-router';
import { EyeOff, Flag } from 'lucide-react';
import { useRestrictedRecord, type RecordType } from '../../api';
import { hasRole } from '../../app/roles';
import { useSignedInMember } from '../../app/useSession';
import { Badge, ButtonLink, Notice } from '../../components';
import { typeLabel } from '../../lib/records';
import { inspectRecordPath, reportFieldLabel } from './reportLabels';
import './ContentReports.css';

// Restricted content as members and reviewers see it (decision record 0021). Members get neutral texts that never
// say what was hidden or why; reviewers, who may inspect the material, get a visible Restricted marker and a link to
// the decision.

/** The neutral stand-in for a link or claim holder the member cannot see. */
export function UnavailableChip({ label = 'Not available' }: { label?: string }) {
  return (
    <span className="unavailable-chip">
      <EyeOff aria-hidden="true" />
      {label}
    </span>
  );
}

/** The reviewer's marker on restricted content, linking to its decisions. */
export function RestrictedMarker({ to }: { to?: string }) {
  const badge = (
    <span className="restricted-marker">
      <Badge tone="danger">
        <Flag aria-hidden="true" className="inline-icon" /> Restricted
      </Badge>
    </span>
  );
  return to ? (
    <Link to={to} aria-label="Restricted: open the decision">
      {badge}
    </Link>
  ) : (
    badge
  );
}

function useIsReviewer(): boolean {
  return hasRole(useSignedInMember().role, 'moderator');
}

/**
 * For Moderators and Administrators on a record page: which parts of the record are hidden from members, with a link
 * to the unfiltered view and the decisions. Members see nothing here.
 */
export function RecordRestrictionNotice({ recordId }: { recordId: string }) {
  const reviewer = useIsReviewer();
  const inspected = useRestrictedRecord(recordId, reviewer);
  const data = inspected.data;
  if (!reviewer || !data) return null;
  const hidden = data.hiddenFields.length + data.hiddenImageIds.length;
  if (hidden === 0 && !data.withheld) return null;
  const parts = [
    ...data.hiddenFields.map((field) => reportFieldLabel(field, data.type)),
    ...(data.hiddenImageIds.length > 0
      ? [data.hiddenImageIds.length === 1 ? 'one image' : `${data.hiddenImageIds.length} images`]
      : []),
  ];
  return (
    <Notice
      tone="warning"
      title={
        <span className="restricted-field">
          <RestrictedMarker /> Members do not see all of this {typeLabel(data.type).toLowerCase()}
        </span>
      }
      actions={
        <ButtonLink to={inspectRecordPath(recordId)} size="small" variant="secondary">
          Inspect restricted content
        </ButtonLink>
      }
    >
      {parts.length > 0
        ? `Hidden after content reports: ${parts.join(', ')}. This page shows what members see.`
        : 'This record is hidden after a content report.'}
    </Notice>
  );
}

/**
 * For Moderators and Administrators who open a record that members cannot open: whether it is withheld after a
 * content report, with a link to inspect it. Renders nothing for members and for records that do not exist.
 */
export function WithheldRecordNotice({ recordId }: { recordId: string }) {
  const reviewer = useIsReviewer();
  const inspected = useRestrictedRecord(recordId, reviewer);
  const data = inspected.data;
  if (!reviewer || !data || !data.withheld) return null;
  return (
    <Notice
      tone="warning"
      title={
        <span className="restricted-field">
          <RestrictedMarker /> Withheld after a content report
        </span>
      }
      actions={
        <ButtonLink to={inspectRecordPath(recordId)} size="small">
          Inspect this {typeLabel(data.type).toLowerCase()}
        </ButtonLink>
      }
    >
      Members cannot open, find, or link to this record. As a reviewer you can inspect it and
      reverse the decision.
    </Notice>
  );
}

/**
 * In the editor, for reviewers: the fields whose current value members cannot see. A hidden value can only be
 * replaced with a new one; leaving the field empty keeps the hidden value.
 */
export function HiddenFieldsNotice({ recordId, type }: { recordId: string; type: RecordType }) {
  const reviewer = useIsReviewer();
  const inspected = useRestrictedRecord(recordId, reviewer);
  const fields = inspected.data?.hiddenFields ?? [];
  if (!reviewer || fields.length === 0) return null;
  return (
    <Notice tone="info" title="Some current values are restricted">
      {fields.map((field) => reportFieldLabel(field, type)).join(', ')}{' '}
      {fields.length === 1 ? 'holds' : 'hold'} a value that was hidden after a content report. The
      form leaves it out. Entering a new value replaces it; leaving the field empty keeps the hidden
      value, and it cannot be published again.{' '}
      <Link to={inspectRecordPath(recordId)}>Inspect restricted content</Link>
    </Notice>
  );
}
