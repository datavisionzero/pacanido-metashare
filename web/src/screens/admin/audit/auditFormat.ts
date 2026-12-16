import type { AuditChange, AuditEntry } from '../../../api';
import { settingLabel } from '../settings/settingFields';
import { creditedName } from '../../../components/creditedName';

// Readable text for audit entries. Unknown actions and values fall back to their codes, so entries of features the
// web app does not know yet remain readable.

// Every action the server can record (AuditActions on the server). A server unit test fails when an action has no
// label here, so keep one line per action and add new ones in the group they belong to.
const ACTION_LABELS: Record<string, string> = {
  // Security events
  'session.sign_in_failed': 'Failed sign-in',
  'session.second_factor_failed': 'Failed two-factor check',
  'two_factor.backup_code_used': 'Backup code used',
  'two_factor.enabled': 'Two-factor authentication enabled',
  'two_factor.disabled': 'Two-factor authentication disabled',
  'two_factor.backup_codes_regenerated': 'Backup codes regenerated',
  'two_factor.reset': 'Two-factor authentication reset',
  'password.changed': 'Password changed',
  'password.recovered': 'Password recovery',
  'password.recovery_codes_generated': 'Recovery codes generated',
  'password.recovery_code_issued': 'Recovery code issued',
  'admin.recovered': 'Emergency Administrator recovery',
  'account.deletion_requested': 'Account deletion requested',
  'account.deletion_cancelled': 'Account deletion cancelled',
  // Share settings and setup
  'setup.completed': 'Setup completed',
  'setting.changed': 'Setting changed',
  'email.test_delivery': 'Test email',
  'object_storage.verified': 'Object storage verified',
  'object_storage.verification_failed': 'Object storage test failed',
  'share_logo.changed': 'Share logo changed',
  'share_logo.removed': 'Share logo removed',
  'share.restored': 'Share restored from backup',
  'share.reopened_after_restore': 'Share reopened after restore',
  // Membership
  'invitation.issued': 'Invitation created',
  'invitation.revoked': 'Invitation revoked',
  'member.role_changed': 'Role changed',
  'member.suspended': 'Account suspended',
  'member.suspension_lifted': 'Suspension lifted',
  'member.suspension_ended': 'Suspension ended',
  'account.deleted': 'Account deleted',
  // Community documents and the metadata profile
  'document.published': 'Document published',
  'document.settings_changed': 'Document setting changed',
  'announcement.published': 'Announcement published',
  'announcement.updated': 'Announcement edited',
  'announcement.deleted': 'Announcement deleted',
  'profile.published': 'Metadata profile published',
  // Catalog moderation
  'record.merged': 'Record merged',
  'moderation.record_archived': 'Record archived',
  'moderation.record_reactivated': 'Record reactivated',
  'moderation.version_removed': 'Version removed',
  'moderation.reserved_hash_transferred': 'Reserved OSHash transferred',
  'moderation.duplicates_merged': 'Duplicates merged',
  'moderation.archived_external_id_corrected': 'Archived external ID corrected',
  'moderation.archived_profile_values_removed': 'Archived profile values removed',
  'archive.record_deleted': 'Archived record deleted',
  'image.hidden': 'Image hidden',
  'image.revealed': 'Image shown again',
  'content.reports_dismissed': 'Content reports dismissed',
  'content.hidden': 'Content hidden',
  'content.restriction_reversed': 'Content restriction reversed',
};

/** Known actions for the filter, in a sensible order. */
export const KNOWN_ACTIONS = Object.keys(ACTION_LABELS);

export function actionLabel(action: string): string {
  if (ACTION_LABELS[action]) return ACTION_LABELS[action];
  const words = action.replace(/[._]/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

const SOURCE_LABELS: Record<string, string> = {
  web: 'Web app',
  api: 'API',
  cli: 'Server console',
  system: 'System',
};

export function sourceLabel(source: string): string {
  return SOURCE_LABELS[source] ?? source;
}

const SUBJECT_LABELS: Record<string, string> = {
  setting: 'Setting',
  invitation: 'Invitation',
  document: 'Document',
  member: 'Account',
  share: 'Share',
  record: 'Record',
  video_version: 'File version',
  hash_association: 'OSHash association',
  image: 'Image',
  object_storage: 'Object storage',
  share_logo: 'Share logo',
  profile: 'Metadata profile',
};

/** The affected account or resource. */
export function subjectText(entry: AuditEntry): string {
  const subject = entry.subject;
  if (!subject) return '—';
  const type = SUBJECT_LABELS[subject.type] ?? subject.type;
  if (subject.type === 'setting' && subject.id)
    return `${type}: ${settingLabel(subject.id)} (${subject.id})`;
  if (subject.label) return `${type}: ${subject.label}`;
  if (subject.id) return `${type}: ${subject.id}`;
  return type;
}

export function actorText(entry: AuditEntry): string {
  if (entry.actor) return creditedName(entry.actor);
  if (entry.source === 'system') return 'System';
  if (entry.source === 'cli') return 'Server console';
  return 'Unknown';
}

/** A JSON value from the log as short text. */
export function valueText(value: unknown): string {
  if (value === undefined || value === null || value === '') return 'none';
  if (typeof value === 'string') return value;
  if (typeof value === 'boolean') return value ? 'on' : 'off';
  if (typeof value === 'number') return value.toLocaleString('en');
  if (Array.isArray(value)) return value.length === 0 ? 'none' : value.map(valueText).join(', ');
  return JSON.stringify(value);
}

export function changeText(
  change: AuditChange,
): { label: string; before: string; after: string } | { label: string; redacted: true } {
  const label = change.key.includes('.') ? settingLabel(change.key) : change.key;
  if (change.redacted) return { label, redacted: true };
  return { label, before: valueText(change.before), after: valueText(change.after) };
}

/** Details without secrets, such as the role of an invitation, as "key: value" pairs. */
export function detailPairs(details: Record<string, unknown> | null | undefined): string[] {
  if (!details) return [];
  return Object.entries(details).map(([key, value]) => `${key}: ${valueText(value)}`);
}
