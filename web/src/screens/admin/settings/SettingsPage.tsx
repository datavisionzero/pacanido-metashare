import { PageTitle } from '../../../app/shell/PageTitle';
import { useEffect, useState } from 'react';
import { Link, Navigate, useLocation, useParams } from 'react-router';
import {
  isApiError,
  useSettings,
  useUpdateSettings,
  type Settings,
  type SettingsGroup,
  type SettingValue,
} from '../../../api';
import { useDocumentTitle } from '../../../app/useSession';
import {
  Button,
  ConfirmDialog,
  LoadingState,
  Notice,
  ServiceFailureState,
  useToast,
} from '../../../components';
import { EmailTestPanel } from './EmailTestPanel';
import { ShareLogoPanel } from './ShareLogoPanel';
import { SettingField, type SecretDraft } from './SettingField';
import {
  consequencesOf,
  fieldSpec,
  sameValue,
  settingFieldId,
  settingLabel,
  validateSetting,
} from './settingFields';
import { withoutKeys } from '../../../lib/forms';
import { NotFoundPage } from '../../NotFoundPage';
import { groupTitle, settingsPath, useSettingsMenu } from './settingsMenu';
import './SettingsPage.css';

type Values = Record<string, SettingValue | undefined>;

function storedValues(settings: Settings): Values {
  const values: Values = {};
  for (const group of settings.groups) {
    for (const setting of group.settings) {
      if (!setting.secret) values[setting.key] = setting.value ?? null;
    }
  }
  return values;
}

function normalize(value: SettingValue | undefined): SettingValue {
  if (value === undefined) return null;
  if (typeof value === 'string') {
    const text = value.trim();
    return text === '' ? null : text;
  }
  return value;
}

/** Short intros for the groups the web app knows. The server's group title is the heading. */
const GROUP_INTROS: Record<string, string> = {
  general: 'How the share presents itself.',
  registration: 'Who can join, the role new members get, and whether they need an email address.',
  email: 'The SMTP server the share sends verification links and invitations through.',
  landing:
    'What signed-out visitors see beside the sign-in form. By default they see only the name and logo.',
  moderation: 'How catalog changes and file matches are published.',
  contributions:
    'How much unpublished work one member can hold. Lowering a limit affects new submissions only; existing work stays.',
  review:
    'Timed automatic approval and the deadlines for requested corrections. A change applies to future submissions and requests; deadlines already set keep their time.',
  security:
    'Who must use two-factor authentication, and how long members can cancel an account deletion. After a stricter policy, members it newly covers must set up two-factor authentication at their next request before they can continue.',
  audit: 'How long the audit log keeps each entry.',
  api_access:
    'Requests per member and day (UTC), shared by all of a member’s keys and both APIs. 0 turns API access off for the role, and its keys get HTTP 403. A change applies to the next request against today’s count. Web sessions never count and stay usable.',
  member_profiles: 'What members can show about themselves.',
};

/** Administration → Share settings, grouped by task as the server groups them. Each group saves on its own. */
export function SettingsPage() {
  const settings = useSettings();
  const { groupId } = useParams();
  const { hash } = useLocation();
  const groups = settings.data?.groups ?? [];
  const group = groups.find((item) => item.id.replaceAll('_', '-') === groupId);
  useDocumentTitle(group ? `${groupTitle(group)} · Share settings` : 'Share settings');

  if (settings.isSuccess && !groupId && groups[0]) {
    // Keep bookmarks and links from the former single-page editor working.
    const fieldGroup = groups.find((item) =>
      item.settings.some((field) => '#' + settingFieldId(field.key) === hash),
    );
    const target =
      fieldGroup ??
      groups.find((item) => '#settings-' + item.id === hash) ??
      groups.find((item) => item.id === 'general') ??
      groups[0];
    return <Navigate replace to={settingsPath(target.id) + (fieldGroup ? hash : '')} />;
  }
  if (settings.isSuccess && !group) return <NotFoundPage />;

  return (
    <div className="page settings-page">
      <PageTitle>Share settings</PageTitle>
      {settings.isPending ? (
        <LoadingState label="Loading the share settings" rows={6} />
      ) : settings.isError ? (
        <ServiceFailureState
          error={settings.error}
          onRetry={() => void settings.refetch()}
          retrying={settings.isFetching}
        />
      ) : (
        group && <SettingsForm settings={settings.data} group={group} />
      )}
    </div>
  );
}

interface PendingSave {
  group: SettingsGroup;
  values: Record<string, SettingValue>;
  consequences: string[];
}

interface GroupMessage {
  tone: 'success' | 'danger';
  text: string;
  /** Errors the server reported for settings in other groups. */
  elsewhere?: { key: string; message: string; group: SettingsGroup }[];
}

function SettingsForm({ settings, group }: { settings: Settings; group: SettingsGroup }) {
  const { hash } = useLocation();
  useEffect(() => {
    if (!hash.startsWith('#setting-')) return;
    // The shell scrolls to the top on a page change. Focus the linked field afterwards.
    const frame = requestAnimationFrame(() => {
      const field = document.getElementById(hash.slice(1));
      field?.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [hash, group.id]);
  const update = useUpdateSettings();
  const toast = useToast();
  const stored = storedValues(settings);
  const [draft, setDraft] = useState<Values>(() => storedValues(settings));
  const [secrets, setSecrets] = useState<Record<string, SecretDraft>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [messages, setMessages] = useState<Record<string, GroupMessage>>({});
  const [confirming, setConfirming] = useState<PendingSave | null>(null);
  const [savingGroup, setSavingGroup] = useState<string | null>(null);

  const groupOf = (key: string) =>
    settings.groups.find((group) => group.settings.some((s) => s.key === key));

  const warningsFor = (key: string) =>
    settings.warnings
      .filter((warning) => warning.keys.includes(key))
      .map((warning) => warning.message);

  const isDirty = (group: SettingsGroup) =>
    group.settings.some((setting) =>
      setting.secret
        ? Boolean(secrets[setting.key]?.text || secrets[setting.key]?.remove)
        : !sameValue(draft[setting.key], stored[setting.key]),
    );

  const clearError = (key: string) =>
    setErrors((current) => (key in current ? withoutKeys(current, [key]) : current));
  const groupKeys = (group: SettingsGroup) => group.settings.map((setting) => setting.key);

  const submit = (save: PendingSave) => {
    const { group, values } = save;
    setSavingGroup(group.id);
    update.mutate(values, {
      onSuccess: (result) => {
        setConfirming(null);
        const fresh = storedValues(result);
        // Keep unsaved edits in other groups; take the stored values of this one.
        setDraft((current) => {
          const next = { ...current };
          for (const setting of group.settings) next[setting.key] = fresh[setting.key];
          return next;
        });
        setSecrets((current) => withoutKeys(current, groupKeys(group)));
        setErrors((current) =>
          Object.fromEntries(
            Object.entries(current).filter(([key]) => groupOf(key)?.id !== group.id),
          ),
        );
        setMessages((current) => ({ ...current, [group.id]: { tone: 'success', text: 'Saved.' } }));
        toast.show({ message: `${groupTitle(group)} saved.` });
      },
      onError: (error) => {
        setConfirming(null);
        if (!isApiError(error)) {
          setMessages((current) => ({
            ...current,
            [group.id]: { tone: 'danger', text: 'The settings could not be saved. Try again.' },
          }));
          return;
        }
        const fieldErrors: Record<string, string> = {};
        const elsewhere: NonNullable<GroupMessage['elsewhere']> = [];
        const general: string[] = [];
        for (const field of error.fields) {
          const owner = groupOf(field.field);
          if (owner) {
            fieldErrors[field.field] ??= field.message;
            if (owner.id !== group.id)
              elsewhere.push({ key: field.field, message: field.message, group: owner });
          } else {
            general.push(field.message);
          }
        }
        setErrors((current) => ({ ...current, ...fieldErrors }));
        const inGroup = Object.keys(fieldErrors).some((key) => groupOf(key)?.id === group.id);
        setMessages((current) => ({
          ...current,
          [group.id]: {
            tone: 'danger',
            text:
              general.join(' ') ||
              (inGroup || elsewhere.length > 0
                ? 'Nothing was saved. Check the highlighted settings.'
                : error.message),
            elsewhere,
          },
        }));
        const first =
          error.fields.find((field) => groupOf(field.field)?.id === group.id) ?? error.fields[0];
        if (first) document.getElementById(settingFieldId(first.field))?.focus();
      },
      onSettled: () => setSavingGroup(null),
    });
  };

  const save = (group: SettingsGroup) => {
    const values: Record<string, SettingValue> = {};
    const found: Record<string, string> = {};
    for (const setting of group.settings) {
      if (setting.secret) {
        const secret = secrets[setting.key];
        if (secret?.remove) values[setting.key] = null;
        else if (secret?.text) values[setting.key] = secret.text;
        continue;
      }
      const value = draft[setting.key];
      if (sameValue(value, stored[setting.key])) continue;
      const problem = validateSetting(fieldSpec(setting), value);
      if (problem) found[setting.key] = problem;
      else values[setting.key] = normalize(value);
    }
    setMessages((current) => withoutKeys(current, [group.id]));
    if (Object.keys(found).length > 0) {
      setErrors((current) => ({ ...current, ...found }));
      const first = group.settings.find((setting) => found[setting.key]);
      if (first) document.getElementById(settingFieldId(first.key))?.focus();
      return;
    }
    if (Object.keys(values).length === 0) return;
    const pending = { group, values, consequences: consequencesOf(values, stored) };
    if (pending.consequences.length > 0) setConfirming(pending);
    else submit(pending);
  };

  const dirtyGroups = settings.groups.filter(isDirty);
  useSettingsMenu(settings.groups, dirtyGroups);
  const dirty = dirtyGroups.includes(group);
  const message = messages[group.id];
  const title = groupTitle(group);
  const warnings = settings.warnings.filter(
    (warning) =>
      (group.id === 'registration' && warning.code === 'minimum_confirmations_recommended') ||
      warning.keys.some((key) => groupOf(key) === group),
  );
  return (
    <>
      {warnings.length > 0 && (
        <Notice tone="warning" title="Recommendations">
          <ul className="settings-warnings">
            {warnings.map((warning) => (
              <li key={warning.code}>
                {warning.message}{' '}
                {settings.groups
                  .filter(
                    (item) =>
                      item !== group &&
                      item.settings.some((field) => warning.keys.includes(field.key)),
                  )
                  .map((item) => (
                    <Link key={item.id} to={settingsPath(item.id)}>
                      {groupTitle(item)}
                    </Link>
                  ))}
              </li>
            ))}
          </ul>
          <p className="text-meta">Recommendations never change a setting on their own.</p>
        </Notice>
      )}

      <section
        key={group.id}
        id={`settings-${group.id}`}
        className="settings-group"
        aria-labelledby={`settings-${group.id}-heading`}
      >
        <div className="settings-group-heading">
          <h2 id={`settings-${group.id}-heading`}>{title}</h2>
          {GROUP_INTROS[group.id] && <p className="text-secondary">{GROUP_INTROS[group.id]}</p>}
        </div>
        <form
          noValidate
          className="settings-fields"
          aria-label={title}
          onSubmit={(event) => {
            event.preventDefault();
            save(group);
          }}
        >
          {group.settings.map((setting) => (
            <SettingField
              key={setting.key}
              setting={setting}
              value={draft[setting.key]}
              onChange={(value) => {
                setDraft((current) => ({ ...current, [setting.key]: value }));
                clearError(setting.key);
              }}
              secret={secrets[setting.key]}
              onSecretChange={(value) => {
                setSecrets((current) => ({ ...current, [setting.key]: value }));
                clearError(setting.key);
              }}
              error={errors[setting.key]}
              warning={warningsFor(setting.key).join(' ') || undefined}
            />
          ))}
          {group.id === 'review' && (
            <p className="text-meta">
              Direct publication for trusted roles is under{' '}
              {settings.groups.some((item) => item.id === 'moderation') ? (
                <Link to={settingsPath('moderation')}>Catalog and moderation</Link>
              ) : (
                'Moderation'
              )}
              . Manual reviews have no time limit. Drafts and unsuccessful submissions are always
              kept for 30 days, with a reminder seven days before deletion.
            </p>
          )}
          {group.id === 'email' && stored['registration.email_policy'] === 'required' && (
            <p className="text-meta">
              Members must verify their email address, so new SMTP settings are saved only after
              they deliver a test message to your own address. Saving sends it.
            </p>
          )}
          {group.id === 'landing' && (
            <p className="text-meta">
              Visitors see only published documents. Write and publish them in{' '}
              <Link to="/admin/documents">Community documents</Link>. Documents that registration
              requires are always readable before joining.
            </p>
          )}
          {group.settings.some(
            (setting) =>
              setting.key === 'artwork.enabled' || setting.key === 'profiles.pictures_enabled',
          ) && (
            <p className="text-meta">
              Artwork and profile pictures need a verified object storage connection. See{' '}
              <Link to="/admin/storage">Storage and artwork</Link> for the connection test and what
              turning artwork off affects.
            </p>
          )}
          {message && (
            <Notice tone={message.tone}>
              <p>{message.text}</p>
              {message.elsewhere && message.elsewhere.length > 0 && (
                <ul className="settings-elsewhere">
                  {message.elsewhere.map((item) => (
                    <li key={item.key}>
                      <Link to={settingsPath(item.group.id) + `#${settingFieldId(item.key)}`}>
                        {settingLabel(item.key)} in {groupTitle(item.group)}
                      </Link>
                      : {item.message}
                    </li>
                  ))}
                </ul>
              )}
            </Notice>
          )}
          <div className="settings-actions">
            <Button
              type="submit"
              variant={dirty ? 'primary' : 'secondary'}
              disabled={!dirty || savingGroup !== null}
              loading={savingGroup === group.id}
            >
              Save {title.toLowerCase()}
            </Button>
            {dirty && (
              <Button
                variant="quiet"
                onClick={() => {
                  setDraft((current) => {
                    const next = { ...current };
                    for (const setting of group.settings) next[setting.key] = stored[setting.key];
                    return next;
                  });
                  setSecrets((current) => withoutKeys(current, groupKeys(group)));
                  for (const setting of group.settings) clearError(setting.key);
                }}
              >
                Undo changes
              </Button>
            )}
          </div>
        </form>
        {group.id === 'email' && <EmailTestPanel status={settings.email} unsaved={dirty} />}
        {group.id === 'general' && <ShareLogoPanel />}
      </section>

      <ConfirmDialog
        open={confirming !== null}
        title={`Save ${confirming ? groupTitle(confirming.group).toLowerCase() : 'settings'}?`}
        confirmLabel="Save changes"
        tone="primary"
        pending={update.isPending}
        onConfirm={() => confirming && submit(confirming)}
        onCancel={() => setConfirming(null)}
      >
        <p>This change has consequences for members:</p>
        <ul className="settings-consequences">
          {confirming?.consequences.map((text) => (
            <li key={text}>{text}</li>
          ))}
        </ul>
      </ConfirmDialog>
    </>
  );
}
