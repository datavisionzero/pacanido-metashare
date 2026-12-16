import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { AuditEntry, Setting } from '../api';
import { Markdown } from '../components';
import { actorText, changeText, subjectText, valueText } from './admin/audit/auditFormat';
import {
  consequencesOf,
  fieldSpec,
  formatSettingValue,
  sameValue,
  settingFieldId,
  validateSetting,
} from './admin/settings/settingFields';
import {
  DEFAULT_OPTIONS,
  emailSummary,
  limitsSummary,
  moderationSummary,
  registrationSummary,
  settingsFor,
  validateCatalogOptions,
  validateEmailOptions,
  validateLimitOptions,
} from './setup/setupOptions';

function setting(key: string, value: Setting['value'], extra: Partial<Setting> = {}): Setting {
  return { key, description: '', value, default: value, secret: false, ...extra };
}

describe('setting fields', () => {
  it('validates ranges, lengths, and addresses like the server', () => {
    const days = fieldSpec(setting('invitations.validity_days', 7));
    expect(validateSetting(days, 0)).toBe('Choose 1 to 90.');
    expect(validateSetting(days, 1.5)).toBe('Enter a whole number.');
    expect(validateSetting(days, 30)).toBeNull();
    const sender = fieldSpec(setting('email.smtp.sender', ''));
    expect(validateSetting(sender, 'not-an-address')).toMatch(/email address/);
    const name = fieldSpec(setting('share.name', 'x'));
    expect(validateSetting(name, 'a'.repeat(101))).toBe('Use at most 100 characters.');
    expect(validateSetting(name, '  ')).toBe('Enter a name for the share.');
  });

  it('compares lists without order and treats empty text as no value', () => {
    expect(sameValue(['videos', 'people'], ['people', 'videos'])).toBe(true);
    expect(sameValue(['videos'], ['videos', 'people'])).toBe(false);
    expect(sameValue('', undefined)).toBe(true);
    expect(sameValue(3, 3)).toBe(true);
  });

  it('formats values with option labels and makes stable ids', () => {
    const mode = fieldSpec(setting('registration.mode', 'invitation'));
    expect(formatSettingValue(mode, 'open')).toBe('Open registration');
    expect(formatSettingValue(fieldSpec(setting('artwork.enabled', false)), false)).toBe('Off');
    expect(settingFieldId('email.smtp.host')).toBe('setting-email-smtp-host');
  });

  it('asks to confirm notable consequences only', () => {
    const current = { 'registration.email_policy': 'optional', 'audit.retention_days': 365 };
    expect(consequencesOf({ 'registration.email_policy': 'required' }, current)[0]).toMatch(
      /must verify an email address/,
    );
    expect(consequencesOf({ 'audit.retention_days': 30 }, current)[0]).toMatch(/older than 30/);
    expect(consequencesOf({ 'audit.retention_days': 400 }, current)).toEqual([]);
    expect(consequencesOf({ 'registration.email_policy': 'optional' }, current)).toEqual([]);
  });
});

describe('audit format', () => {
  const entry: AuditEntry = {
    id: 1,
    occurredAt: '2026-01-01T00:00:00Z',
    category: 'administration',
    action: 'setting.changed',
    outcome: 'success',
    source: 'web',
    subject: { type: 'setting', id: 'share.name' },
  };

  it('describes the affected setting and the actor', () => {
    expect(subjectText(entry)).toBe('Setting: Share name (share.name)');
    expect(actorText(entry)).toBe('Unknown');
    expect(actorText({ ...entry, actor: { username: 'admin', deleted: false } })).toBe('admin');
    // While community profiles are off the actor's role is credited too.
    expect(
      actorText({ ...entry, actor: { username: 'admin', deleted: false, role: 'administrator' } }),
    ).toBe('admin (Administrator)');
    expect(actorText({ ...entry, source: 'system' })).toBe('System');
  });

  it('shows before and after, and never a redacted value', () => {
    expect(changeText({ key: 'share.name', before: 'Old', after: 'New' })).toEqual({
      label: 'Share name',
      before: 'Old',
      after: 'New',
    });
    expect(changeText({ key: 'email.smtp.password', redacted: true })).toEqual({
      label: 'SMTP password',
      redacted: true,
    });
    expect(valueText(['videos', 'people'])).toBe('videos, people');
    expect(valueText(null)).toBe('none');
  });
});

describe('setup options', () => {
  it('sends nothing for the defaults', () => {
    expect(settingsFor(DEFAULT_OPTIONS)).toBeUndefined();
    expect(registrationSummary(DEFAULT_OPTIONS)).toMatch(/^Invitation only\./);
    expect(emailSummary(DEFAULT_OPTIONS, '')).toBe(
      'Optional for members. No email server (SMTP) is needed.',
    );
  });

  it('checks the email server fields and the policy against the Administrator address', () => {
    const required = { ...DEFAULT_OPTIONS, emailPolicy: 'required' as const, smtpPort: '0' };
    expect(validateEmailOptions(required, '')).toEqual({
      'settings.emailPolicy': expect.stringMatching(/needs your own email address/) as string,
      'settings.smtp.host': 'Enter the SMTP server.',
      'settings.smtp.port': 'Choose a port from 1 to 65535.',
      'settings.smtp.senderAddress': 'Enter a sender address.',
    });
    const disabled = { ...DEFAULT_OPTIONS, emailPolicy: 'disabled' as const };
    expect(validateEmailOptions(disabled, 'admin@example.org')).toHaveProperty(
      'settings.emailPolicy',
    );
    expect(validateEmailOptions(DEFAULT_OPTIONS, '')).toEqual({});
  });

  it('sends only the moderation rules and limits that differ from the defaults', () => {
    expect(moderationSummary(DEFAULT_OPTIONS)).toContain(
      'No automatic approval: a reviewer decides every submission.',
    );
    expect(limitsSummary(DEFAULT_OPTIONS)).toBe(
      '10,000 requests per member and day for every role.',
    );
    const chosen = {
      ...DEFAULT_OPTIONS,
      artwork: 'off' as const,
      minimumConfirmations: '2',
      directPublication: false,
      automaticApprovalEnabled: true,
      automaticApprovalHours: '72',
      correctionCloseHours: '96',
      dailyLimits: { ...DEFAULT_OPTIONS.dailyLimits, reader: '1000', moderator: '0' },
    };
    expect(settingsFor(chosen)).toEqual({
      artworkEnabled: false,
      minimumConfirmations: 2,
      directPublication: false,
      automaticApprovalEnabled: true,
      automaticApprovalHours: 72,
      correctionCloseHours: 96,
      dailyApiLimits: { reader: 1000, moderator: 0 },
    });
    expect(limitsSummary(chosen)).toContain('Readers: 1,000');
    expect(limitsSummary(chosen)).toContain('Moderators: no API access');
    // Hours for automatic approval are only sent while it is on.
    expect(settingsFor({ ...DEFAULT_OPTIONS, automaticApprovalHours: '72' })).toBeUndefined();
  });

  it('checks the moderation rules and limits like the server', () => {
    expect(validateCatalogOptions(DEFAULT_OPTIONS)).toEqual({});
    expect(validateLimitOptions(DEFAULT_OPTIONS)).toEqual({});
    expect(
      validateCatalogOptions({
        ...DEFAULT_OPTIONS,
        correctionReminderHours: '48',
        correctionCloseHours: '24',
      }),
    ).toEqual({
      'settings.correctionReminderHours': expect.stringMatching(
        /must come before the submission closes/,
      ) as string,
    });
    expect(
      validateCatalogOptions({
        ...DEFAULT_OPTIONS,
        minimumConfirmations: '-1',
        automaticApprovalEnabled: true,
        automaticApprovalHours: '0',
      }),
    ).toEqual({
      'settings.minimumConfirmations': 'Enter a whole number, 0 or more.',
      'settings.automaticApprovalHours': 'Choose 1 to 8,760 hours.',
    });
    expect(
      validateLimitOptions({
        ...DEFAULT_OPTIONS,
        dailyLimits: { ...DEFAULT_OPTIONS.dailyLimits, contributor: '10000001', reader: '' },
      }),
    ).toEqual({
      'settings.dailyApiLimits.reader': 'Choose 0 to 10,000,000 requests per day.',
      'settings.dailyApiLimits.contributor': 'Choose 0 to 10,000,000 requests per day.',
    });
  });
});

describe('Markdown', () => {
  it('shows raw HTML as text and drops unsafe links', () => {
    const { container } = render(
      <Markdown>
        {
          '# Rules\n\n<script>alert(1)</script> <b>bold</b>\n\n[bad](javascript:alert(1)) [good](https://example.org)\n\n![img](https://example.org/i.png)'
        }
      </Markdown>,
    );
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('b')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(screen.getByRole('heading', { name: 'Rules' }).tagName).toBe('H2');
    expect(screen.getByText('bad').closest('a')?.getAttribute('href') ?? '').not.toMatch(
      /javascript/,
    );
    const good = screen.getByRole('link', { name: 'good' });
    expect(good).toHaveAttribute('target', '_blank');
    expect(good.getAttribute('rel')).toContain('noopener');
  });
});
