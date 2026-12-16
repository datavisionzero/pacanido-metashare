import { useState, type SubmitEvent } from 'react';
import { Bell, UserRound } from 'lucide-react';
import { useOwnProfile, useUpdateBio, type Account } from '../../api';
import {
  Button,
  ButtonLink,
  Notice,
  TextArea,
  memberProfilePath,
  useToast,
} from '../../components';
import {
  BIO_LIMIT,
  NOTIFICATION_SETTINGS_PATH,
  communityErrorMessage,
  communityFieldMessage,
} from './communityText';
import { tooLong } from '../../lib/forms';

/** The account page's community profile: the short bio other members read, and a link to the public view. */
export function BioSection({ account }: { account: Account }) {
  const profile = useOwnProfile();
  const [editing, setEditing] = useState(false);
  if (!profile.data?.communityProfiles) return null;
  const bio = profile.data.bio;
  return (
    <section className="section" aria-labelledby="account-bio-heading">
      <div className="section-heading">
        <h2 id="account-bio-heading">Community profile</h2>
        <ButtonLink
          to={memberProfilePath(account.username)}
          variant="quiet"
          size="small"
          icon={<UserRound />}
        >
          View your profile
        </ButtonLink>
      </div>
      <p className="text-secondary">
        Signed-in members see your name, picture, role, join date, contribution counts, and this
        short bio. Your email address and activity stay private.
      </p>
      {profile.data.bioRestricted && (
        <Notice tone="warning">
          Administrators hid your profile after a report. Change the bio to show a new one.
        </Notice>
      )}
      {editing ? (
        <BioForm initial={bio ?? ''} onDone={() => setEditing(false)} />
      ) : (
        <div className="community-bio-row">
          <p className="community-text">{bio ?? <span className="text-muted">No bio yet.</span>}</p>
          <Button variant="quiet" size="small" onClick={() => setEditing(true)}>
            {bio ? 'Change' : 'Add a bio'}
          </Button>
        </div>
      )}
    </section>
  );
}

function BioForm({ initial, onDone }: { initial: string; onDone: () => void }) {
  const update = useUpdateBio();
  const toast = useToast();
  const [value, setValue] = useState(initial);
  const [lengthError, setLengthError] = useState<string | null>(null);
  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const text = value.trim();
    const problem = tooLong(text, BIO_LIMIT);
    setLengthError(problem);
    if (problem) {
      document.getElementById('account-bio')?.focus();
      return;
    }
    update.mutate(text || null, {
      onSuccess: () => {
        toast.show({
          message: text ? 'Your bio was saved.' : 'Your bio was removed.',
          tone: 'success',
        });
        onDone();
      },
    });
  };
  const error = lengthError ?? communityFieldMessage(update.error, 'bio');
  return (
    <form noValidate onSubmit={submit} className="stack">
      <TextArea
        id="account-bio"
        label="Bio"
        optional
        rows={3}
        limit={BIO_LIMIT}
        hint={`Up to ${BIO_LIMIT} characters. Leave it empty to remove it.`}
        value={value}
        onChange={(event) => {
          setValue(event.target.value);
          setLengthError(null);
        }}
        error={error}
      />
      {update.isError && !error && (
        <Notice tone="danger">{communityErrorMessage(update.error)}</Notice>
      )}
      <div className="row">
        <Button type="submit" variant="primary" size="small" loading={update.isPending}>
          Save
        </Button>
        <Button variant="quiet" size="small" onClick={onDone} disabled={update.isPending}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

/** The account page's pointer to the per-type delivery settings. */
export function NotificationSettingsSection() {
  return (
    <section className="section" aria-labelledby="account-notifications-heading">
      <h2 id="account-notifications-heading">Notifications</h2>
      <p className="text-secondary">
        Every notice appears in the app. Choose which types also arrive by email at once or in a
        daily summary.
      </p>
      <div>
        <ButtonLink to={NOTIFICATION_SETTINGS_PATH} variant="secondary" icon={<Bell />}>
          Notification settings
        </ButtonLink>
      </div>
    </section>
  );
}
