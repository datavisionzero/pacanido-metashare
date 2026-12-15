import { Download } from 'lucide-react';
import { profilePaths, useActiveProfile } from '../../api';
import { CopyValue, LoadingState } from '../../components';

/**
 * The active profile as a pacanido library sees it (vision: profile compatibility across installations). Standard
 * fields work with every library profile; a custom profile needs the same profile ID and at least its revision.
 */
export function ConnectionProfile() {
  const profile = useActiveProfile();

  if (profile.isPending) return <LoadingState label="Loading the active profile" rows={1} />;
  // The page stays useful without it; pacanido reports the profile when it connects.
  if (profile.isError) return null;

  const active = profile.data;
  if (active.builtIn) {
    return (
      <div className="connection-profile" data-profile="standard">
        <p>
          <span className="connection-profile-label">Active profile</span> <strong>Standard</strong>
        </p>
        <p className="text-meta">
          The share sends only standard fields, so a library on any profile can connect and import
          them. Nothing needs to be installed in pacanido.
        </p>
      </div>
    );
  }

  return (
    <div className="connection-profile" data-profile="custom">
      <p>
        <span className="connection-profile-label">Active profile</span>{' '}
        <strong>{active.name}</strong>
        {active.publisherRevision ? `, revision ${active.publisherRevision}` : ''}
      </p>
      <p className="row text-meta">
        Profile ID <CopyValue value={active.id} label="profile ID" />
      </p>
      <p className="text-meta">
        Install this profile in pacanido under <strong>System → Profiles</strong> and use it for the
        library you connect. Only libraries on this profile ID can import its custom fields. A fresh
        installation can install the current revision directly; earlier revisions are not needed.
      </p>
      <p>
        <a
          className="button button-secondary button-small"
          href={profilePaths.profileExport}
          download
        >
          <Download aria-hidden="true" />
          Download profile
        </a>
      </p>
    </div>
  );
}
