import type { Setting, SettingValue } from '../../../api';
import { characterCount, looksLikeEmail } from '../../../lib/forms';
import { DOCUMENT_TITLES } from '../../documents/documentLabels';

// How each share setting is edited. The server sends the groups, keys, descriptions, values, and defaults; this file
// adds labels and controls for the keys the web app knows. Unknown keys fall back to a control for their value type,
// so a new server setting is editable before the web app learns about it.

export interface ChoiceOption {
  value: string;
  label: string;
  description?: string;
}

export type Control =
  | {
      kind: 'text';
      inputType?: 'text' | 'email';
      maxLength?: number;
      placeholder?: string;
      /** The message when the field is left empty, for settings the web app should not clear. */
      requiredMessage?: string;
    }
  | { kind: 'number'; min?: number; max?: number }
  | { kind: 'checkbox'; label: string }
  | { kind: 'radio'; options: readonly ChoiceOption[] }
  | { kind: 'select'; options: readonly ChoiceOption[] }
  | { kind: 'checklist'; options: readonly ChoiceOption[] }
  | { kind: 'secret' };

export interface FieldSpec {
  label: string;
  control: Control;
  /** More help below the server's description, for settings whose effect is easy to misread. */
  help?: string;
}

/** How the archive retention works, shown with the setting (decision record 0019). */
export const ARCHIVE_RETENTION_HELP =
  '0 keeps archived records indefinitely. A positive number deletes an archived record that many days after its latest archival. An open reactivation or reassignment request defers the deletion until it is decided. A change applies to records archived afterwards; existing deadlines stay.';

export const SHARE_NAME_MAX = 100;

/** The bounds of a role's daily API limit (decision record 0023). */
export const DAILY_API_LIMIT_MAX = 10_000_000;

/** Roles in the order of the settings, with the plural the labels and confirmations use. */
const API_LIMIT_ROLES = [
  ['reader', 'Readers'],
  ['contributor', 'Contributors'],
  ['trusted_contributor', 'Trusted Contributors'],
  ['moderator', 'Moderators'],
  ['administrator', 'Administrators'],
] as const;

function apiLimitKey(role: string): string {
  return `api.daily_limit.${role}`;
}

const API_LIMITS: Record<string, FieldSpec> = Object.fromEntries(
  API_LIMIT_ROLES.map(([role, plural]) => [
    apiLimitKey(role),
    {
      label: `Daily limit for ${plural}`,
      control: { kind: 'number', min: 0, max: DAILY_API_LIMIT_MAX },
    } satisfies FieldSpec,
  ]),
);

const KNOWN: Record<string, FieldSpec> = {
  'share.name': {
    label: 'Share name',
    control: {
      kind: 'text',
      maxLength: SHARE_NAME_MAX,
      requiredMessage: 'Enter a name for the share.',
    },
  },
  'registration.mode': {
    label: 'How members join',
    control: {
      kind: 'radio',
      options: [
        {
          value: 'invitation',
          label: 'Invitation only',
          description: 'New members need an invitation link from an Administrator.',
        },
        {
          value: 'open',
          label: 'Open registration',
          description: 'Anyone who can reach the share can create an account.',
        },
      ],
    },
  },
  'registration.default_role': {
    label: 'Default role',
    control: {
      kind: 'radio',
      options: [
        {
          value: 'reader',
          label: 'Reader',
          description: 'Browse, identify files, and confirm matches.',
        },
        {
          value: 'contributor',
          label: 'Contributor',
          description: 'Also submit catalog changes and add file versions.',
        },
      ],
    },
  },
  'registration.email_policy': {
    label: 'Email addresses',
    control: {
      kind: 'radio',
      options: [
        {
          value: 'disabled',
          label: 'Disabled',
          description: 'Registration does not ask for an address.',
        },
        {
          value: 'optional',
          label: 'Optional',
          description: 'Members may add an address. Works without email delivery.',
        },
        {
          value: 'required',
          label: 'Required and verified',
          description:
            'Members verify an address before they can use the share. Needs working email delivery.',
        },
      ],
    },
  },
  'invitations.validity_days': {
    label: 'Invitation validity (days)',
    control: { kind: 'number', min: 1, max: 90 },
  },
  'email.smtp.enabled': {
    label: 'Email delivery',
    control: { kind: 'checkbox', label: 'Send email through the SMTP server below' },
  },
  'email.smtp.host': {
    label: 'SMTP server',
    control: { kind: 'text', maxLength: 253, placeholder: 'smtp.example.org' },
  },
  'email.smtp.port': { label: 'Port', control: { kind: 'number', min: 1, max: 65535 } },
  'email.smtp.security': {
    label: 'Connection security',
    control: {
      kind: 'select',
      options: [
        { value: 'start_tls', label: 'STARTTLS (usually port 587)' },
        { value: 'tls', label: 'TLS (usually port 465)' },
        { value: 'none', label: 'None (private network only)' },
      ],
    },
  },
  'email.smtp.username': { label: 'SMTP user name', control: { kind: 'text', maxLength: 256 } },
  'email.smtp.password': { label: 'SMTP password', control: { kind: 'secret' } },
  'email.smtp.sender': {
    label: 'Sender address',
    control: { kind: 'text', inputType: 'email', placeholder: 'share@example.org' },
  },
  'landing.show_description': {
    label: 'Community Description',
    control: { kind: 'checkbox', label: 'Show the published Community Description to visitors' },
  },
  'landing.documents': {
    label: 'Public documents',
    control: {
      kind: 'checklist',
      options: (
        ['community_rules', 'contribution_guidelines', 'privacy_policy', 'legal_notice'] as const
      ).map((kind) => ({ value: kind, label: DOCUMENT_TITLES[kind] })),
    },
  },
  'landing.counts': {
    label: 'Public totals',
    control: {
      kind: 'checklist',
      options: [
        { value: 'videos', label: 'Videos' },
        { value: 'people', label: 'People' },
        { value: 'studios', label: 'Studios' },
        { value: 'members', label: 'Members' },
      ],
    },
  },
  'contributions.direct_publication': {
    label: 'Direct publication',
    control: {
      kind: 'checkbox',
      label: 'Trusted roles publish their own catalog edits without review',
    },
  },
  'contributions.max_open_submissions': {
    label: 'Open submissions per member',
    control: { kind: 'number', min: 1 },
  },
  'review.automatic_approval.enabled': {
    label: 'Automatic approval',
    control: {
      kind: 'checkbox',
      label:
        'Publish eligible submissions when the waiting period ends without a reviewer stepping in',
    },
  },
  'review.automatic_approval.hours': {
    label: 'Waiting period (hours)',
    control: { kind: 'number', min: 1, max: 8760 },
  },
  'review.automatic_approval.allow_potential_duplicates': {
    label: 'Potential duplicates',
    control: {
      kind: 'checkbox',
      label: 'Also approve submissions with potential duplicates automatically',
    },
  },
  'review.corrections.reminder_hours': {
    label: 'Remind the contributor after (hours)',
    control: { kind: 'number', min: 1, max: 8760 },
  },
  'review.corrections.close_hours': {
    label: 'Close the submission after (hours)',
    control: { kind: 'number', min: 1, max: 8760 },
  },
  'matches.minimum_confirmations': {
    label: 'Minimum confirmations',
    help: 'Automatic file observations and manual checks count once per member. The supplier never counts.',
    control: { kind: 'number', min: 0 },
  },
  'artwork.enabled': {
    label: 'Catalog artwork',
    control: { kind: 'checkbox', label: 'Members can upload covers and images' },
  },
  'profiles.pictures_enabled': {
    label: 'Profile pictures',
    control: { kind: 'checkbox', label: 'Members can upload a profile picture' },
  },
  'security.two_factor_policy': {
    label: 'Two-factor authentication',
    control: {
      kind: 'radio',
      options: [
        {
          value: 'optional',
          label: 'Optional',
          description: 'Every member can turn it on. Nobody must.',
        },
        {
          value: 'privileged_accounts',
          label: 'Privileged accounts',
          description: 'Required for Moderators and Administrators.',
        },
        {
          value: 'trusted_accounts',
          label: 'Trusted accounts',
          description: 'Required for Trusted Contributors, Moderators, and Administrators.',
        },
        {
          value: 'all_accounts',
          label: 'All accounts',
          description: 'Required for every member, including Readers and Contributors.',
        },
      ],
    },
  },
  'accounts.deletion_grace_days': {
    label: 'Deletion grace period (days)',
    control: { kind: 'number', min: 0, max: 365 },
  },
  'archive.retention_days': {
    label: 'Keep archived records for (days)',
    control: { kind: 'number', min: 0, max: 36500 },
    help: ARCHIVE_RETENTION_HELP,
  },
  'audit.retention_days': {
    label: 'Keep audit entries for (days)',
    control: { kind: 'number', min: 1, max: 3650 },
  },
  ...API_LIMITS,
};

/** Who a 2FA policy covers, for the confirmation of a change. Optional covers nobody. */
const TWO_FACTOR_COVERAGE: Record<string, string> = {
  privileged_accounts: 'Moderators and Administrators',
  trusted_accounts: 'Trusted Contributors, Moderators, and Administrators',
  all_accounts: 'All members',
};

/** A readable label for a key the web app does not know, for example "contributions.max_open" → "Max open". */
function labelFromKey(key: string): string {
  const last = key.split('.').pop() ?? key;
  const words = last.replace(/_/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

export function settingFieldId(key: string): string {
  return `setting-${key.replace(/[^a-z0-9]+/gi, '-')}`;
}

export function fieldSpec(setting: Setting): FieldSpec {
  const known = KNOWN[setting.key];
  if (known) return known;
  const sample = setting.value ?? setting.default;
  if (setting.secret) return { label: labelFromKey(setting.key), control: { kind: 'secret' } };
  if (typeof sample === 'boolean') {
    return { label: labelFromKey(setting.key), control: { kind: 'checkbox', label: 'On' } };
  }
  if (typeof sample === 'number')
    return { label: labelFromKey(setting.key), control: { kind: 'number' } };
  return { label: labelFromKey(setting.key), control: { kind: 'text' } };
}

/** The label of a setting in messages, such as "SMTP server". */
export function settingLabel(key: string): string {
  return KNOWN[key]?.label ?? labelFromKey(key);
}

/** A value as text, for the default and for confirmations. */
export function formatSettingValue(spec: FieldSpec, value: SettingValue | undefined): string {
  if (value === null || value === undefined || value === '') return 'None';
  const control = spec.control;
  if (control.kind === 'checkbox') return value === true ? 'On' : 'Off';
  if ((control.kind === 'radio' || control.kind === 'select') && typeof value === 'string') {
    return control.options.find((option) => option.value === value)?.label ?? value;
  }
  if (Array.isArray(value)) {
    if (value.length === 0) return 'None';
    const options = control.kind === 'checklist' ? control.options : [];
    return value
      .map((item) => options.find((option) => option.value === item)?.label ?? item)
      .join(', ');
  }
  if (typeof value === 'number') return value.toLocaleString('en');
  return String(value);
}

export function sameValue(a: SettingValue | undefined, b: SettingValue | undefined): boolean {
  const left = a === undefined || a === '' ? null : a;
  const right = b === undefined || b === '' ? null : b;
  if (Array.isArray(left) || Array.isArray(right)) {
    if (!Array.isArray(left) || !Array.isArray(right) || left.length !== right.length) return false;
    const sorted = [...right].sort();
    return [...left].sort().every((item, index) => item === sorted[index]);
  }
  return left === right;
}

/** Checks what the browser can check before saving. The server checks everything again. */
export function validateSetting(spec: FieldSpec, value: SettingValue | undefined): string | null {
  const control = spec.control;
  if (control.kind === 'number') {
    if (typeof value !== 'number' || !Number.isInteger(value)) return 'Enter a whole number.';
    if (control.min !== undefined && control.max !== undefined) {
      if (value < control.min || value > control.max) {
        return `Choose ${control.min.toLocaleString('en')} to ${control.max.toLocaleString('en')}.`;
      }
    } else if (control.min !== undefined && value < control.min) {
      return `Choose ${control.min} or more.`;
    }
  }
  if (
    control.kind === 'text' &&
    control.requiredMessage &&
    (value === null || value === undefined)
  ) {
    return control.requiredMessage;
  }
  if (control.kind === 'text' && typeof value === 'string') {
    const text = value.trim();
    if (!text && control.requiredMessage) return control.requiredMessage;
    if (control.maxLength && characterCount(text) > control.maxLength) {
      return `Use at most ${control.maxLength} characters.`;
    }
    if (control.inputType === 'email' && text && !looksLikeEmail(text)) {
      return 'Enter an email address such as share@example.org.';
    }
  }
  return null;
}

/**
 * Plain-language consequences of a change that an Administrator confirms before it is saved, for example requiring
 * verified email addresses. Returns nothing for ordinary changes.
 */
export function consequencesOf(
  changes: Record<string, SettingValue>,
  current: Record<string, SettingValue | undefined>,
): string[] {
  const result: string[] = [];
  const changed = (key: string) => key in changes && !sameValue(changes[key], current[key]);
  if (changed('registration.email_policy') && changes['registration.email_policy'] === 'required') {
    result.push(
      'Every member must verify an email address before using the share. Members without a verified address, including those signed in now, can only reach the verification step until they open the link from their email.',
    );
  }
  if (changed('registration.email_policy') && changes['registration.email_policy'] === 'disabled') {
    result.push('Registration stops asking for email addresses.');
  }
  if (changed('registration.mode') && changes['registration.mode'] === 'open') {
    result.push('Anyone who can reach this share can create an account without an invitation.');
  }
  if (
    changed('registration.default_role') &&
    changes['registration.default_role'] === 'contributor'
  ) {
    result.push('Members who join without an invitation can submit catalog changes right away.');
  }
  if (changed('email.smtp.enabled') && changes['email.smtp.enabled'] === false) {
    result.push('The share stops sending email, including verification links and invitations.');
  }
  if (changed('security.two_factor_policy')) {
    const covered = TWO_FACTOR_COVERAGE[String(changes['security.two_factor_policy'])];
    if (covered) {
      result.push(
        `${covered} without two-factor authentication must set it up before they can continue, including those signed in now. Until then their API keys do not work.`,
      );
    } else {
      result.push('Members may turn two-factor authentication off again.');
    }
  }
  const grace = changes['accounts.deletion_grace_days'];
  if (changed('accounts.deletion_grace_days') && grace === 0) {
    result.push(
      'Account deletion becomes immediate and irreversible. Members can no longer cancel a deletion.',
    );
  }
  if (changed('artwork.enabled') && changes['artwork.enabled'] === false) {
    result.push(
      'Catalog images stop being delivered at once and their upload controls disappear. Pending image changes lose automatic approval and wait for a manual decision. Stored images and the share logo stay. Storage and artwork lists the affected submissions before you switch.',
    );
  }
  if (
    changed('review.automatic_approval.enabled') &&
    changes['review.automatic_approval.enabled'] === false
  ) {
    result.push(
      'Pending automatic approvals are cancelled at once. Those submissions wait for a manual decision, and switching it on again does not restart their timers.',
    );
  }
  if (
    changed('review.automatic_approval.allow_potential_duplicates') &&
    changes['review.automatic_approval.allow_potential_duplicates'] === false
  ) {
    result.push(
      'Pending automatic approvals of submissions with potential duplicates are cancelled at once.',
    );
  }
  if (
    changed('contributions.direct_publication') &&
    changes['contributions.direct_publication'] === false
  ) {
    result.push(
      'Trusted Contributors, Moderators, and Administrators need another reviewer’s approval for their own catalog edits. Their pending automatic approvals are cancelled.',
    );
  }
  for (const [role, plural] of API_LIMIT_ROLES) {
    const key = apiLimitKey(role);
    const next = changes[key];
    const previous = current[key];
    if (!changed(key) || typeof next !== 'number') continue;
    if (next === 0) {
      result.push(
        `${plural} lose API access at once: requests with their keys get HTTP 403 until the limit is raised. The web app stays available.`,
      );
    } else if (previous === 0) {
      result.push(
        `${plural} regain API access with ${next.toLocaleString('en')} requests per day.`,
      );
    } else if (typeof previous === 'number' && next < previous) {
      result.push(
        `${plural} who already made ${next.toLocaleString('en')} or more requests today get HTTP 429 until midnight UTC. The web app stays available.`,
      );
    }
  }
  const retention = changes['audit.retention_days'];
  const before = current['audit.retention_days'];
  if (
    changed('audit.retention_days') &&
    typeof retention === 'number' &&
    typeof before === 'number' &&
    retention < before
  ) {
    result.push(
      `Audit entries older than ${retention} days disappear from the log at once and are deleted at the next daily cleanup.`,
    );
  }
  return result;
}
