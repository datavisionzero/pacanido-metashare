import { useDocumentTitle } from '../../app/useSession';
import { LimitedLayout } from './LimitedLayout';

/** A limited session whose step this version of the web app does not know. Reloading may bring a newer app. */
export function UnknownStepPage() {
  useDocumentTitle('Action required');
  return (
    <LimitedLayout>
      <div className="limited-intro">
        <h1>Action required</h1>
        <p className="text-secondary">
          Your account needs a step this page cannot show, so access is limited for now. Reload the
          page, or sign out and contact an Administrator.
        </p>
      </div>
    </LimitedLayout>
  );
}
