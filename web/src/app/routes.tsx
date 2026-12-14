import { Navigate, Route, Routes } from 'react-router';
import { UserCheck } from 'lucide-react';
import { ButtonLink, EmptyState } from '../components';
import { ApiAccessPage } from '../screens/account/ApiAccessPage';
import { InvitationsPage } from '../screens/admin/InvitationsPage';
import { HomePage } from '../screens/home/HomePage';
import { JoinPage } from '../screens/join/JoinPage';
import { useFragmentToken } from '../screens/join/useFragmentToken';
import { NotAvailableYet } from '../screens/NotAvailableYet';
import { NotFoundPage } from '../screens/NotFoundPage';
import { SearchPage } from '../screens/SearchPage';
import { SetupWizard } from '../screens/setup/SetupWizard';
import { SignInPage } from '../screens/signin/SignInPage';
import { API_ACCESS_PATH } from './navigation';
import { PLANNED_ROUTES } from './plannedRoutes';
import { RequireRole } from './RequireRole';
import { AppShell } from './shell/AppShell';
import { memberName, useSignedInMember } from './useSession';

/** Before setup: every path leads to the setup wizard. */
export function SetupRoutes() {
  return (
    <Routes>
      <Route path="/setup" element={<SetupWizard />} />
      <Route path="*" element={<Navigate to="/setup" replace />} />
    </Routes>
  );
}

/**
 * Signed out: the sign-in page renders in place of any requested path, so the same path opens
 * after sign-in. Only registration has its own route.
 */
export function SignedOutRoutes() {
  return (
    <Routes>
      <Route path="/join" element={<JoinPage />} />
      <Route path="/setup" element={<Navigate to="/" replace />} />
      <Route path="*" element={<SignInPage />} />
    </Routes>
  );
}

/** Signed in: the app shell with every destination. */
export function SignedInRoutes() {
  return (
    <Routes>
      <Route element={<AppShell />}>
        <Route index element={<HomePage />} />
        <Route path="search" element={<SearchPage />} />
        <Route path={API_ACCESS_PATH.slice(1)} element={<ApiAccessPage />} />
        <Route
          path="admin/invitations"
          element={
            <RequireRole role="administrator">
              <InvitationsPage />
            </RequireRole>
          }
        />
        <Route path="review" element={<Navigate to="/review/submissions" replace />} />
        {PLANNED_ROUTES.map((route) => (
          <Route
            key={route.path}
            path={route.path}
            element={
              <RequireRole role={route.minRole}>
                <NotAvailableYet title={route.title} purpose={route.purpose} />
              </RequireRole>
            }
          />
        ))}
        <Route path="join" element={<AlreadySignedIn />} />
        <Route path="setup" element={<Navigate to="/" replace />} />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}

function AlreadySignedIn() {
  // Clear an invitation token from the address bar even though it cannot be used here.
  useFragmentToken();
  const member = useSignedInMember();
  return (
    <EmptyState
      icon={<UserCheck />}
      headingLevel={1}
      title="You are already signed in"
      actions={
        <ButtonLink to="/" variant="secondary">
          Go to Home
        </ButtonLink>
      }
    >
      <p>
        You are signed in as {memberName(member)}. To use an invitation for a new account, sign out
        first and open the link again.
      </p>
    </EmptyState>
  );
}
