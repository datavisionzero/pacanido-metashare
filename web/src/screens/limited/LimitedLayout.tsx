import type { ReactNode } from 'react';
import { LogOut } from 'lucide-react';
import { useNavigate } from 'react-router';
import { useSignOut } from '../../api';
import { memberName, shareDisplayName, useShare, useSignedInMember } from '../../app/useSession';
import { Button, ShareLogo, useToast } from '../../components';
import './Limited.css';

/**
 * The frame of a limited session: the member is signed in but must complete one step, such as verifying an email
 * address or acknowledging a document, before the rest of the app opens. Only sign-out is offered besides the step.
 */
export function LimitedLayout({ children }: { children: ReactNode }) {
  const share = useShare();
  const member = useSignedInMember();
  const signOut = useSignOut();
  const navigate = useNavigate();
  const toast = useToast();

  return (
    <div className="limited">
      <header className="limited-header">
        <div className="limited-brand">
          <ShareLogo share={share} size={30} />
          <span>{shareDisplayName(share)}</span>
        </div>
        <div className="limited-account">
          <span className="text-meta limited-member">Signed in as {memberName(member)}</span>
          <Button
            variant="quiet"
            size="small"
            icon={<LogOut />}
            loading={signOut.isPending}
            onClick={() => {
              void signOut
                .mutateAsync()
                .catch(() => undefined)
                .finally(() => {
                  void navigate('/', { replace: true });
                  toast.show({ message: 'You are signed out.', tone: 'info' });
                });
            }}
          >
            Sign out
          </Button>
        </div>
      </header>
      <main id="main" className="limited-main" tabIndex={-1}>
        {children}
      </main>
    </div>
  );
}
