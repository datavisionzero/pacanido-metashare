import type { ReactNode } from 'react';
import { Link } from 'react-router';
import type { Role } from '../api';
import { roleLabel } from '../app/roles';
import { ArtworkImage } from './ArtworkImage';
import { useMemberLink } from './memberLinkContext';
import './MemberName.css';

/**
 * A member as views credit them: the username, the current picture's ID while profile pictures are on, and the role
 * while community profiles are off (the profile page shows it otherwise).
 */
export interface CreditedMember {
  username: string;
  pictureImageId?: string | null;
  role?: Role | null;
}

function initials(name: string): string {
  const letters = name.replace(/[^\p{L}\p{N}]/gu, '').slice(0, 2);
  return (letters || '?').toUpperCase();
}

/**
 * A small round profile picture in a fixed box. Without a picture it shows the member's initials, as the account menu
 * does. The initials come from CSS, so the surrounding text reads as the username alone.
 */
export function MemberAvatar({
  member,
  size = 'small',
}: {
  member: CreditedMember;
  size?: 'small' | 'medium' | 'large';
}) {
  return (
    <span
      className={`member-avatar member-avatar-${size}`}
      data-initials={member.pictureImageId ? undefined : initials(member.username)}
      aria-hidden="true"
    >
      {member.pictureImageId && (
        <ArtworkImage
          key={member.pictureImageId}
          id={member.pictureImageId}
          variant="full"
          ratio={1}
          fit="cover"
        />
      )}
    </span>
  );
}

/**
 * A credited member: picture and username together, linked to the profile page while profiles are on, and the role
 * while community profiles are off. Every place that credits a member uses this component, or `creditedName` for plain
 * text, so the role is never left out (vision: "only the username, optional profile picture, and role wherever the
 * member is credited"). Without a member, for example work done by Metashare itself, it shows `fallback`.
 */
export function MemberName({
  member,
  strong = false,
  fallback = null,
}: {
  member: CreditedMember | null | undefined;
  strong?: boolean;
  fallback?: ReactNode;
}) {
  if (!member) return <>{fallback}</>;
  return <CreditedMemberName member={member} strong={strong} />;
}

function CreditedMemberName({ member, strong }: { member: CreditedMember; strong: boolean }) {
  const Name = strong ? 'strong' : 'span';
  const to = useMemberLink(member.username);
  return (
    <span className="member-name-inline">
      <MemberAvatar member={member} />
      {to ? (
        <Link to={to} className="member-name-link">
          <Name>{member.username}</Name>
        </Link>
      ) : (
        <Name>{member.username}</Name>
      )}
      {member.role && <span className="member-role">{roleLabel(member.role)}</span>}
    </span>
  );
}
