import { Navigate, Route, Routes, useSearchParams } from 'react-router';
import type { ReactNode } from 'react';
import { UserCheck } from 'lucide-react';
import { ButtonLink, EmptyState } from '../components';
import { ApiAccessPage } from '../screens/account/ApiAccessPage';
import { InvitationsPage } from '../screens/admin/InvitationsPage';
import { BrowsePage } from '../screens/browse/BrowsePage';
import { ContributionsPage } from '../screens/contributions/ContributionsPage';
import { PreviewPage } from '../screens/contributions/PreviewPage';
import { RevisionPage } from '../screens/contributions/RevisionPage';
import { SubmissionPage } from '../screens/contributions/SubmissionPage';
import { AddPage, AddRecordPage } from '../screens/editor/AddPages';
import { DraftEditorPage, EditRecordPage } from '../screens/editor/EditPages';
import { HomePage } from '../screens/home/HomePage';
import { JoinPage } from '../screens/join/JoinPage';
import { useFragmentToken } from '../screens/join/useFragmentToken';
import { NotAvailableYet } from '../screens/NotAvailableYet';
import { NotFoundPage } from '../screens/NotFoundPage';
import { RecordPage } from '../screens/record/RecordPage';
import { ReviewQueuePage } from '../screens/review/ReviewQueuePage';
import { ReviewSubmissionPage } from '../screens/review/ReviewSubmissionPage';
import { SetupWizard } from '../screens/setup/SetupWizard';
import { SignInPage } from '../screens/signin/SignInPage';
import { COLLECTIONS } from '../lib/records';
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
        <Route path="search" element={<SearchRedirect />} />
        <Route path="browse" element={<Navigate to="/browse/videos" replace />} />
        <Route path="browse/:collection" element={<BrowsePage />} />
        {COLLECTIONS.map(({ id }) => (
          <Route key={id} path={`${id}/:id`} element={<RecordPage />} />
        ))}
        {COLLECTIONS.map(({ id }) => (
          <Route
            key={`${id}-edit`}
            path={`${id}/:id/edit`}
            element={contributor(<EditRecordPage />)}
          />
        ))}
        <Route path="add" element={contributor(<AddPage />)} />
        <Route path="add/:type" element={contributor(<AddRecordPage />)} />
        <Route path="contributions" element={contributor(<ContributionsPage />)} />
        <Route path="contributions/drafts/:draftId" element={contributor(<DraftEditorPage />)} />
        <Route
          path="contributions/drafts/:draftId/preview"
          element={contributor(<PreviewPage />)}
        />
        <Route
          path="contributions/submissions/:submissionId"
          element={contributor(<SubmissionPage />)}
        />
        <Route
          path="contributions/submissions/:submissionId/revise"
          element={contributor(<RevisionPage />)}
        />
        <Route
          path="review/submissions"
          element={
            <RequireRole role="moderator">
              <ReviewQueuePage />
            </RequireRole>
          }
        />
        <Route
          path="review/submissions/:submissionId"
          element={
            <RequireRole role="moderator">
              <ReviewSubmissionPage />
            </RequireRole>
          }
        />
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

function contributor(element: ReactNode) {
  return <RequireRole role="contributor">{element}</RequireRole>;
}

/** The former search route: global search now opens Browse → Videos with the query. */
function SearchRedirect() {
  const [params] = useSearchParams();
  const query = params.get('q')?.trim();
  return (
    <Navigate
      to={query ? `/browse/videos?q=${encodeURIComponent(query)}` : '/browse/videos'}
      replace
    />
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
