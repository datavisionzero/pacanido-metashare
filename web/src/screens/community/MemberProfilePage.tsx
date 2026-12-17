import { useState } from 'react';
import { useParams } from 'react-router';
import { Flag, Mail, Pencil, UserRound } from 'lucide-react';
import { isApiError, useMemberProfile } from '../../api';
import { roleLabel } from '../../app/roles';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Button,
  ButtonLink,
  EmptyState,
  LoadingState,
  MemberAvatar,
  ServiceFailureState,
} from '../../components';
import { formatDate } from '../../lib/format';
import { ReportContentDialog, type ReportTarget } from '../reports/ReportContentDialog';
import { ADMIN_MESSAGES_PATH } from './communityText';
import './Community.css';

/**
 * A member's public profile for signed-in members: name, picture, role, join date, short bio, and contribution
 * counts. Email, sign-in, and moderation details are never part of it. The server hides restricted names, pictures,
 * and bios, and answers 404 while profiles are off or for members who cannot be shown.
 */
export function MemberProfilePage() {
  const { username = '' } = useParams();
  const viewer = useSignedInMember();
  const profile = useMemberProfile(username);
  const [report, setReport] = useState<ReportTarget | null>(null);
  useDocumentTitle(profile.data ? (profile.data.displayName ?? profile.data.username) : 'Profile');

  if (profile.isPending) return <LoadingState label="Loading the profile" rows={2} />;
  if (profile.isError) {
    if (isApiError(profile.error) && profile.error.status === 404) {
      return (
        <EmptyState icon={<UserRound />} headingLevel={1} title="This profile is not available">
          <p>
            {profile.error.code === 'profiles_disabled'
              ? 'Member profiles are turned off on this share.'
              : 'There is no active member with this username.'}
          </p>
        </EmptyState>
      );
    }
    return (
      <ServiceFailureState
        headingLevel={1}
        error={profile.error}
        onRetry={() => void profile.refetch()}
        retrying={profile.isFetching}
      />
    );
  }

  const data = profile.data;
  const name = data.displayName ?? data.username;
  const isAdministrator = viewer.role === 'administrator';
  return (
    <div className="page page-narrow">
      <div className="member-profile-header">
        <MemberAvatar
          member={{ username: data.username, pictureImageId: data.pictureImageId }}
          size="large"
        />
        <div className="member-profile-heading">
          <h1>{name}</h1>
          <p className="text-secondary">
            {data.displayName ? `${data.username} · ` : ''}
            {roleLabel(data.role)} · Joined {formatDate(data.joinedAt)}
          </p>
        </div>
        <div className="row member-profile-actions">
          {data.isSelf ? (
            <ButtonLink to="/account" variant="secondary" size="small" icon={<Pencil />}>
              Edit your profile
            </ButtonLink>
          ) : (
            <>
              {isAdministrator && (
                <ButtonLink
                  to={`${ADMIN_MESSAGES_PATH}?to=${encodeURIComponent(data.username)}`}
                  variant="secondary"
                  size="small"
                  icon={<Mail />}
                >
                  Message
                </ButtonLink>
              )}
              <Button
                variant="quiet"
                size="small"
                icon={<Flag />}
                onClick={() => setReport({ kind: 'profile', username: data.username })}
              >
                Report
              </Button>
            </>
          )}
        </div>
      </div>
      {data.bio && <p className="community-text member-profile-bio">{data.bio}</p>}
      <dl className="member-profile-counts" aria-label="Contributions">
        <div>
          <dt>Published contributions</dt>
          <dd>{data.counts.publishedContributions}</dd>
        </div>
        <div>
          <dt>OSHashes submitted</dt>
          <dd>{data.counts.osHashesSubmitted}</dd>
        </div>
        <div>
          <dt>Matches confirmed or observed</dt>
          <dd>{data.counts.matchesConfirmed}</dd>
        </div>
      </dl>
      <ReportContentDialog target={report} onClose={() => setReport(null)} />
    </div>
  );
}
