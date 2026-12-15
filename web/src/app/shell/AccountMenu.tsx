import { ChevronDown, CircleUser, KeyRound, LogOut, Mail } from 'lucide-react';
import { useNavigate } from 'react-router';
import { useProfilePicture, useSignOut, type Member } from '../../api';
import { ArtworkImage, Menu, useToast } from '../../components';
import { ACCOUNT_PATH, API_ACCESS_PATH } from '../navigation';
import { roleLabel } from '../roles';
import { memberName } from '../useSession';

function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  const letters =
    parts.length > 1 ? `${parts[0]?.[0] ?? ''}${parts[1]?.[0] ?? ''}` : name.slice(0, 2);
  return letters.toUpperCase();
}

/** The avatar menu with the account page, API access, and sign out. */
export function AccountMenu({ member }: { member: Member }) {
  const signOut = useSignOut();
  const navigate = useNavigate();
  const toast = useToast();
  const name = memberName(member);
  const picture = useProfilePicture();
  const pictureId = picture.data?.imageId ?? null;

  return (
    <Menu
      label="Account menu"
      triggerClassName="account-trigger"
      trigger={
        <>
          <span className="avatar" aria-hidden="true">
            {pictureId ? (
              <ArtworkImage key={pictureId} id={pictureId} variant="full" ratio={1} fit="cover" />
            ) : (
              initials(name)
            )}
          </span>
          <ChevronDown aria-hidden="true" className="account-chevron" />
        </>
      }
      header={
        <>
          <strong>{name}</strong>
          <span className="text-meta">
            {member.displayName ? `${member.username} · ` : ''}
            {roleLabel(member.role)}
          </span>
        </>
      }
      items={[
        { key: 'account', label: 'Account', icon: <CircleUser />, to: ACCOUNT_PATH },
        { key: 'api', label: 'API access', icon: <KeyRound />, to: API_ACCESS_PATH },
        { key: 'messages', label: 'Messages', icon: <Mail />, to: '/messages' },
        {
          key: 'sign-out',
          label: 'Sign out',
          icon: <LogOut />,
          onSelect: () => {
            // The shell unmounts once the session ends, so continue from the promise.
            void signOut
              .mutateAsync()
              .catch(() => undefined)
              .finally(() => {
                void navigate('/', { replace: true });
                toast.show({ message: 'You are signed out.', tone: 'info' });
              });
          },
        },
      ]}
    />
  );
}
