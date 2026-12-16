import type { EmailPolicy, RegistrationMode, SetupLimitRole, SetupSettings } from '../../api';
import { looksLikeEmail, type FieldErrors } from '../../lib/forms';

// The optional setup steps. Their defaults match the server's: invitation-only registration with Reader as the
// default role, optional email addresses, no SMTP server, artwork whenever object storage is verified, direct
// publication for trusted roles, no automatic approval, correction reminders after 24 hours and closure after 48,
// 10,000 API requests per member and day for every role, invitations valid for 7 days, and audit log entries kept
// for 90 days. Unattended setup (`setup init`) accepts the same settings.

export const LIMIT_ROLES: readonly { role: SetupLimitRole; label: string }[] = [
  { role: 'reader', label: 'Readers' },
  { role: 'contributor', label: 'Contributors' },
  { role: 'trusted_contributor', label: 'Trusted Contributors' },
  { role: 'moderator', label: 'Moderators' },
  { role: 'administrator', label: 'Administrators' },
];

export const DEFAULT_DAILY_LIMIT = 10_000;
export const MAX_DAILY_LIMIT = 10_000_000;
export const MAX_HOURS = 8_760;
export const DEFAULT_INVITATION_DAYS = 7;
export const MIN_INVITATION_DAYS = 1;
export const MAX_INVITATION_DAYS = 90;
export const DEFAULT_AUDIT_RETENTION_DAYS = 90;
export const MIN_AUDIT_RETENTION_DAYS = 1;
export const MAX_AUDIT_RETENTION_DAYS = 3_650;

export interface SetupOptions {
  registration: RegistrationMode;
  defaultRole: 'reader' | 'contributor';
  invitationValidityDays: string;
  emailPolicy: EmailPolicy;
  smtpEnabled: boolean;
  smtpHost: string;
  smtpPort: string;
  smtpSecurity: 'start_tls' | 'tls' | 'none';
  smtpUsername: string;
  smtpPassword: string;
  smtpSender: string;
  artwork: 'auto' | 'off';
  minimumConfirmations: string;
  directPublication: boolean;
  automaticApprovalEnabled: boolean;
  automaticApprovalHours: string;
  automaticApprovalWithPotentialDuplicates: boolean;
  correctionReminderHours: string;
  correctionCloseHours: string;
  dailyLimits: Record<SetupLimitRole, string>;
  auditRetentionDays: string;
}

export const DEFAULT_OPTIONS: SetupOptions = {
  registration: 'invitation',
  defaultRole: 'reader',
  invitationValidityDays: String(DEFAULT_INVITATION_DAYS),
  emailPolicy: 'optional',
  smtpEnabled: false,
  smtpHost: '',
  smtpPort: '587',
  smtpSecurity: 'start_tls',
  smtpUsername: '',
  smtpPassword: '',
  smtpSender: '',
  artwork: 'auto',
  minimumConfirmations: '0',
  directPublication: true,
  automaticApprovalEnabled: false,
  automaticApprovalHours: '24',
  automaticApprovalWithPotentialDuplicates: false,
  correctionReminderHours: '24',
  correctionCloseHours: '48',
  dailyLimits: {
    reader: '10000',
    contributor: '10000',
    trusted_contributor: '10000',
    moderator: '10000',
    administrator: '10000',
  },
  auditRetentionDays: String(DEFAULT_AUDIT_RETENTION_DAYS),
};

/** The option keys of the catalog and moderation step, which its Skip button resets. */
export const CATALOG_KEYS = [
  'artwork',
  'minimumConfirmations',
  'directPublication',
  'automaticApprovalEnabled',
  'automaticApprovalHours',
  'automaticApprovalWithPotentialDuplicates',
  'correctionReminderHours',
  'correctionCloseHours',
] as const satisfies readonly (keyof SetupOptions)[];

/** A whole number typed into a field, or null when the text is not one. */
export function wholeNumber(text: string): number | null {
  const trimmed = text.trim();
  return /^\d+$/.test(trimmed) ? Number(trimmed) : null;
}

/** Whether the server will recommend a confirmation threshold for these options. */
export function recommendsConfirmations(options: SetupOptions): boolean {
  return options.registration === 'open' || options.defaultRole === 'contributor';
}

/** The settings to send: only what differs from the defaults, or undefined when nothing does. */
export function settingsFor(options: SetupOptions): SetupSettings | undefined {
  const settings: SetupSettings = {};
  if (options.registration !== DEFAULT_OPTIONS.registration)
    settings.registration = options.registration;
  if (options.defaultRole !== DEFAULT_OPTIONS.defaultRole)
    settings.defaultRole = options.defaultRole;
  const invitationDays = wholeNumber(options.invitationValidityDays);
  if (invitationDays !== null && invitationDays !== DEFAULT_INVITATION_DAYS)
    settings.invitationValidityDays = invitationDays;
  if (options.emailPolicy !== DEFAULT_OPTIONS.emailPolicy)
    settings.emailPolicy = options.emailPolicy;
  if (options.smtpEnabled || options.emailPolicy === 'required') {
    const port = Number(options.smtpPort);
    settings.smtp = {
      host: options.smtpHost.trim(),
      ...(options.smtpPort.trim() && Number.isInteger(port) ? { port } : {}),
      security: options.smtpSecurity,
      ...(options.smtpUsername.trim() ? { username: options.smtpUsername.trim() } : {}),
      ...(options.smtpPassword ? { password: options.smtpPassword } : {}),
      senderAddress: options.smtpSender.trim(),
    };
  }
  if (options.artwork === 'off') settings.artworkEnabled = false;
  const number = (
    key:
      | 'minimumConfirmations'
      | 'automaticApprovalHours'
      | 'correctionReminderHours'
      | 'correctionCloseHours',
  ) => {
    const value = wholeNumber(options[key]);
    if (value !== null && value !== wholeNumber(DEFAULT_OPTIONS[key])) settings[key] = value;
  };
  number('minimumConfirmations');
  if (options.directPublication !== DEFAULT_OPTIONS.directPublication)
    settings.directPublication = options.directPublication;
  if (options.automaticApprovalEnabled) {
    settings.automaticApprovalEnabled = true;
    number('automaticApprovalHours');
    if (options.automaticApprovalWithPotentialDuplicates)
      settings.automaticApprovalWithPotentialDuplicates = true;
  }
  number('correctionReminderHours');
  number('correctionCloseHours');
  const limits: Partial<Record<SetupLimitRole, number>> = {};
  for (const { role } of LIMIT_ROLES) {
    const value = wholeNumber(options.dailyLimits[role]);
    if (value !== null && value !== DEFAULT_DAILY_LIMIT) limits[role] = value;
  }
  if (Object.keys(limits).length > 0) settings.dailyApiLimits = limits;
  const retention = wholeNumber(options.auditRetentionDays);
  if (retention !== null && retention !== DEFAULT_AUDIT_RETENTION_DAYS)
    settings.auditRetentionDays = retention;
  return Object.keys(settings).length > 0 ? settings : undefined;
}

/** Checks the catalog and moderation step before moving on. The server checks the same rules again. */
export function validateCatalogOptions(options: SetupOptions): FieldErrors {
  const errors: FieldErrors = {};
  if (wholeNumber(options.minimumConfirmations) === null) {
    errors['settings.minimumConfirmations'] = 'Enter a whole number, 0 or more.';
  }
  if (options.automaticApprovalEnabled) {
    const hours = wholeNumber(options.automaticApprovalHours);
    if (hours === null || hours < 1 || hours > MAX_HOURS) {
      errors['settings.automaticApprovalHours'] =
        `Choose 1 to ${MAX_HOURS.toLocaleString('en-US')} hours.`;
    }
  }
  const reminder = wholeNumber(options.correctionReminderHours);
  const close = wholeNumber(options.correctionCloseHours);
  if (reminder === null || reminder < 1 || reminder > MAX_HOURS) {
    errors['settings.correctionReminderHours'] =
      `Choose 1 to ${MAX_HOURS.toLocaleString('en-US')} hours.`;
  }
  if (close === null || close < 1 || close > MAX_HOURS) {
    errors['settings.correctionCloseHours'] =
      `Choose 1 to ${MAX_HOURS.toLocaleString('en-US')} hours.`;
  }
  if (
    reminder !== null &&
    close !== null &&
    !errors['settings.correctionReminderHours'] &&
    !errors['settings.correctionCloseHours'] &&
    reminder >= close
  ) {
    errors['settings.correctionReminderHours'] =
      'The reminder must come before the submission closes. Choose fewer hours for the reminder or more for closure.';
  }
  return errors;
}

/** Checks the registration step before moving on. The server checks the same rule again. */
export function validateRegistrationOptions(options: SetupOptions): FieldErrors {
  const errors: FieldErrors = {};
  const days = wholeNumber(options.invitationValidityDays);
  if (days === null || days < MIN_INVITATION_DAYS || days > MAX_INVITATION_DAYS) {
    errors['settings.invitationValidityDays'] =
      `Choose ${MIN_INVITATION_DAYS} to ${MAX_INVITATION_DAYS} days.`;
  }
  return errors;
}

/** Checks the limits and audit log step before the review. */
export function validateLimitOptions(options: SetupOptions): FieldErrors {
  const errors: FieldErrors = {};
  const retention = wholeNumber(options.auditRetentionDays);
  if (
    retention === null ||
    retention < MIN_AUDIT_RETENTION_DAYS ||
    retention > MAX_AUDIT_RETENTION_DAYS
  ) {
    errors['settings.auditRetentionDays'] =
      `Choose ${MIN_AUDIT_RETENTION_DAYS} to ${MAX_AUDIT_RETENTION_DAYS.toLocaleString('en-US')} days.`;
  }
  for (const { role } of LIMIT_ROLES) {
    const value = wholeNumber(options.dailyLimits[role]);
    if (value === null || value > MAX_DAILY_LIMIT) {
      errors[`settings.dailyApiLimits.${role}`] =
        `Choose 0 to ${MAX_DAILY_LIMIT.toLocaleString('en-US')} requests per day.`;
    }
  }
  return errors;
}

export function artworkSummary(options: SetupOptions): string {
  return options.artwork === 'off'
    ? 'Off. You can turn it on later under Administration → Storage and artwork.'
    : 'On when the operator configured object storage and its connection test passes, otherwise off until storage is connected.';
}

export function moderationSummary(options: SetupOptions): string[] {
  const confirmations = wholeNumber(options.minimumConfirmations) ?? 0;
  const lines = [
    confirmations === 0
      ? 'Lookups report every published match as exact.'
      : `Lookups report a match as exact after ${confirmations} independent confirmation${confirmations === 1 ? '' : 's'}, or at once when a Trusted Contributor or above supplied it.`,
    options.directPublication
      ? 'Trusted Contributors, Moderators, and Administrators publish their own edits directly.'
      : 'Every edit waits for another Moderator or Administrator.',
    options.automaticApprovalEnabled
      ? `Submissions nobody decides are approved after ${options.automaticApprovalHours.trim()} hours${options.automaticApprovalWithPotentialDuplicates ? ', including potential duplicates' : ''}.`
      : 'No automatic approval: a reviewer decides every submission.',
    `After a request for changes, a reminder after ${options.correctionReminderHours.trim()} hours and closure after ${options.correctionCloseHours.trim()} hours.`,
  ];
  return lines;
}

export function limitsSummary(options: SetupOptions): string {
  const values = LIMIT_ROLES.map(
    ({ role }) => wholeNumber(options.dailyLimits[role]) ?? DEFAULT_DAILY_LIMIT,
  );
  if (values.every((value) => value === DEFAULT_DAILY_LIMIT)) {
    return `${DEFAULT_DAILY_LIMIT.toLocaleString('en-US')} requests per member and day for every role.`;
  }
  return LIMIT_ROLES.map(
    ({ label }, index) =>
      `${label}: ${values[index] === 0 ? 'no API access' : (values[index] ?? DEFAULT_DAILY_LIMIT).toLocaleString('en-US')}`,
  ).join(' · ');
}

/** Checks the email step before the review. The server checks the same rules again. */
export function validateEmailOptions(
  options: SetupOptions,
  administratorEmail: string,
): FieldErrors {
  const errors: FieldErrors = {};
  if (options.emailPolicy === 'required' && !administratorEmail) {
    errors['settings.emailPolicy'] =
      'Required and verified needs your own email address: setup sends a test message to it. Go back to step 1 and enter it.';
  }
  if (options.emailPolicy === 'disabled' && administratorEmail) {
    errors['settings.emailPolicy'] =
      'While email is disabled, the Administrator has no address either. Go back to step 1 and leave it empty.';
  }
  if (options.smtpEnabled || options.emailPolicy === 'required') {
    if (!options.smtpHost.trim()) errors['settings.smtp.host'] = 'Enter the SMTP server.';
    else if (/\s/.test(options.smtpHost.trim())) {
      errors['settings.smtp.host'] = 'Enter a host name without spaces.';
    }
    const port = Number(options.smtpPort);
    if (!Number.isInteger(port) || port < 1 || port > 65535) {
      errors['settings.smtp.port'] = 'Choose a port from 1 to 65535.';
    }
    if (!options.smtpSender.trim())
      errors['settings.smtp.senderAddress'] = 'Enter a sender address.';
    else if (!looksLikeEmail(options.smtpSender.trim())) {
      errors['settings.smtp.senderAddress'] = 'Enter a sender address such as share@example.org.';
    }
  }
  return errors;
}

export function registrationSummary(options: SetupOptions): string {
  const role = options.defaultRole === 'contributor' ? 'Contributor' : 'Reader';
  const days = wholeNumber(options.invitationValidityDays) ?? DEFAULT_INVITATION_DAYS;
  const validity = ` Invitations are valid for ${days} day${days === 1 ? '' : 's'}.`;
  return options.registration === 'open'
    ? `Open registration. New members join as ${role}.${validity}`
    : `Invitation only. Members join through a link from an Administrator. Without an invitation the default role would be ${role}.${validity}`;
}

export function auditRetentionSummary(options: SetupOptions): string {
  const days = wholeNumber(options.auditRetentionDays) ?? DEFAULT_AUDIT_RETENTION_DAYS;
  return `Entries are kept for ${days.toLocaleString('en-US')} day${days === 1 ? '' : 's'}, then deleted with their IP addresses.`;
}

export function emailSummary(options: SetupOptions, administratorEmail: string): string {
  const smtp = options.smtpEnabled || options.emailPolicy === 'required';
  const delivery = smtp
    ? ` Email is sent through ${options.smtpHost.trim() || 'the SMTP server'}.`
    : '';
  switch (options.emailPolicy) {
    case 'disabled':
      return 'Disabled. Registration does not ask for an email address.';
    case 'required':
      return `Required and verified.${delivery} Setup sends a test message to ${administratorEmail || 'your address'} before it finishes.`;
    default:
      return smtp
        ? `Optional for members.${delivery}`
        : 'Optional for members. No email server (SMTP) is needed.';
  }
}

/** Server field paths of the catalog and moderation step, mapped to control ids. */
export const CATALOG_IDS = {
  'settings.artworkEnabled': 'setup-artwork',
  'settings.minimumConfirmations': 'setup-minimum-confirmations',
  'settings.directPublication': 'setup-direct-publication',
  'settings.automaticApprovalEnabled': 'setup-automatic-approval',
  'settings.automaticApprovalHours': 'setup-automatic-approval-hours',
  'settings.automaticApprovalWithPotentialDuplicates': 'setup-automatic-approval-duplicates',
  'settings.correctionReminderHours': 'setup-correction-reminder',
  'settings.correctionCloseHours': 'setup-correction-close',
};

/** Server field paths of the limits and audit log step, mapped to control ids. */
export const LIMIT_IDS = {
  ...(Object.fromEntries(
    LIMIT_ROLES.map(({ role }) => [`settings.dailyApiLimits.${role}`, `setup-limit-${role}`]),
  ) as Record<string, string>),
  'settings.auditRetentionDays': 'setup-audit-retention',
} as Record<string, string>;
