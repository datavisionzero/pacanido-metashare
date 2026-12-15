import type { EmailPolicy, RegistrationMode, SetupSettings } from '../../api';
import { looksLikeEmail, type FieldErrors } from '../../lib/forms';

// The optional setup steps. Their defaults match the server's: invitation-only registration with Reader as the
// default role, optional email addresses, and no SMTP server.

export interface SetupOptions {
  registration: RegistrationMode;
  defaultRole: 'reader' | 'contributor';
  emailPolicy: EmailPolicy;
  smtpEnabled: boolean;
  smtpHost: string;
  smtpPort: string;
  smtpSecurity: 'start_tls' | 'tls' | 'none';
  smtpUsername: string;
  smtpPassword: string;
  smtpSender: string;
}

export const DEFAULT_OPTIONS: SetupOptions = {
  registration: 'invitation',
  defaultRole: 'reader',
  emailPolicy: 'optional',
  smtpEnabled: false,
  smtpHost: '',
  smtpPort: '587',
  smtpSecurity: 'start_tls',
  smtpUsername: '',
  smtpPassword: '',
  smtpSender: '',
};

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
  return Object.keys(settings).length > 0 ? settings : undefined;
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
  return options.registration === 'open'
    ? `Open registration. New members join as ${role}.`
    : `Invitation only. Members join through a link from an Administrator. Without an invitation the default role would be ${role}.`;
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
