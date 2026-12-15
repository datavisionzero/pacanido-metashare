import { useRefreshBootstrap } from '../../api';
import { useDocumentTitle } from '../../app/useSession';
import { TwoFactorEnrollmentFlow } from '../account/security/TwoFactorEnrollmentFlow';
import '../account/security/Security.css';
import { LimitedLayout } from './LimitedLayout';

/**
 * Mandatory enrollment: the share's policy, or an Administrator's reset, requires two-factor authentication for this
 * account. Until it is on, the member can only set it up or sign out. The rest of the app opens after the member
 * saves the backup codes.
 */
export function EnrollmentStepPage() {
  useDocumentTitle('Set up two-factor authentication');
  const refreshBootstrap = useRefreshBootstrap();
  return (
    <LimitedLayout>
      <div className="limited-intro">
        <h1>Set up two-factor authentication</h1>
        <p className="text-secondary">
          This share requires two-factor authentication for your account, so you need to set it up
          before you continue.
        </p>
      </div>
      <section className="limited-card" aria-label="Two-factor authentication setup">
        <TwoFactorEnrollmentFlow
          idPrefix="step-enroll"
          onComplete={() => void refreshBootstrap()}
        />
      </section>
      <p className="text-meta">
        Cannot set it up right now? Sign out and come back later. If you forgot your password, sign
        out and choose “Forgot your password?” on the sign-in page.
      </p>
    </LimitedLayout>
  );
}
