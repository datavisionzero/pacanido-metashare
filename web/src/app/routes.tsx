import { Navigate, Route, Routes, useSearchParams } from 'react-router';
import type { ReactNode } from 'react';
import { UserCheck } from 'lucide-react';
import { ButtonLink, EmptyState } from '../components';
import { AccountPage } from '../screens/account/AccountPage';
import { ApiAccessPage } from '../screens/account/ApiAccessPage';
import { AdminHomePage } from '../screens/admin/AdminHomePage';
import { AuditLogPage } from '../screens/admin/audit/AuditLogPage';
import { DocumentEditorPage } from '../screens/admin/documents/DocumentEditorPage';
import { DocumentsAdminPage } from '../screens/admin/documents/DocumentsAdminPage';
import { InvitationsPage } from '../screens/admin/InvitationsPage';
import { SettingsPage } from '../screens/admin/settings/SettingsPage';
import { BrowsePage } from '../screens/browse/BrowsePage';
import { ContributionsPage } from '../screens/contributions/ContributionsPage';
import { PreviewPage } from '../screens/contributions/PreviewPage';
import { SubmissionPage } from '../screens/contributions/SubmissionPage';
import { AddPage, AddVideoPage } from '../screens/editor/AddPages';
import { PublicDocumentPage } from '../screens/documents/PublicDocumentPage';
import { DraftEditorPage, EditVideoPage } from '../screens/editor/EditPages';
import { HelpDocumentPage } from '../screens/help/HelpDocumentPage';
import { HelpPage } from '../screens/help/HelpPage';
import { PendingAcknowledgmentsPage } from '../screens/help/PendingAcknowledgmentsPage';
import { HomePage } from '../screens/home/HomePage';
import { JoinPage } from '../screens/join/JoinPage';
import { useFragmentToken } from '../screens/join/useFragmentToken';
import { AcknowledgmentStepPage } from '../screens/limited/AcknowledgmentStepPage';
import { VerificationStepPage } from '../screens/limited/VerificationStepPage';
import { NotAvailableYet } from '../screens/NotAvailableYet';
import { NotFoundPage } from '../screens/NotFoundPage';
import { RecordPage } from '../screens/record/RecordPage';
import { ReviewQueuePage } from '../screens/review/ReviewQueuePage';
import { ReviewSubmissionPage } from '../screens/review/ReviewSubmissionPage';
import { SetupWizard } from '../screens/setup/SetupWizard';
import { SignInPage } from '../screens/signin/SignInPage';
import { VerifyEmailPage } from '../screens/verify/VerifyEmailPage';
import { COLLECTIONS } from '../lib/records';
import { ACCOUNT_PATH, API_ACCESS_PATH } from './navigation';
import { PLANNED_ROUTES } from './plannedRoutes';
import { RequireRole } from './RequireRole';
import { RequireWriteAccess } from './RequireWriteAccess';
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
 * Signed out: the landing page with the sign-in form renders in place of any requested path, so the
 * same path opens after sign-in. Registration, email verification, and the public community
 * documents have their own routes.
 */
export function SignedOutRoutes() {
  return (
    <Routes>
      <Route path="/join" element={<JoinPage />} />
      <Route path="/verify-email" element={<VerifyEmailPage frame="public" />} />
      <Route path="/help/documents/:kind" element={<PublicDocumentPage />} />
      <Route path="/setup" element={<Navigate to="/" replace />} />
      <Route path="*" element={<SignInPage />} />
    </Routes>
  );
}

/**
 * A limited session: the member is signed in but must verify an email address or acknowledge
 * documents first. Every other path shows that step; the verification link keeps working.
 */
export function LimitedRoutes({ reason }: { reason: string }) {
  return (
    <Routes>
      <Route path="/verify-email" element={<VerifyEmailPage frame="limited" />} />
      <Route path="/setup" element={<Navigate to="/" replace />} />
      <Route
        path="*"
        element={
          reason === 'email_verification_required' ? (
            <VerificationStepPage />
          ) : (
            <AcknowledgmentStepPage />
          )
        }
      />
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
        <Route path="videos/:id/edit" element={editor(<EditVideoPage />)} />
        {COLLECTIONS.map(({ id }) => (
          <Route key={id} path={`${id}/:id`} element={<RecordPage />} />
        ))}
        <Route path="add" element={editor(<AddPage />)} />
        <Route path="add/video" element={editor(<AddVideoPage />)} />
        <Route path="contributions" element={contributor(<ContributionsPage />)} />
        <Route path="contributions/drafts/:draftId" element={editor(<DraftEditorPage />)} />
        <Route path="contributions/drafts/:draftId/preview" element={editor(<PreviewPage />)} />
        <Route
          path="contributions/submissions/:submissionId"
          element={contributor(<SubmissionPage />)}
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
        {/* Membership: account, help and community documents, and administration. */}
        <Route path={ACCOUNT_PATH.slice(1)} element={<AccountPage />} />
        <Route path="verify-email" element={<VerifyEmailPage frame="shell" />} />
        <Route path="help" element={<HelpPage />} />
        <Route path="help/acknowledgments" element={<PendingAcknowledgmentsPage />} />
        <Route path="help/documents/:kind" element={<HelpDocumentPage />} />
        <Route path="admin" element={administrator(<AdminHomePage />)} />
        <Route path="admin/invitations" element={administrator(<InvitationsPage />)} />
        <Route path="admin/settings" element={administrator(<SettingsPage />)} />
        <Route path="admin/documents" element={administrator(<DocumentsAdminPage />)} />
        <Route path="admin/documents/:kind" element={administrator(<DocumentEditorPage />)} />
        <Route path="admin/audit-log" element={administrator(<AuditLogPage />)} />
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

/** A Contributor screen that makes changes: paused while an acknowledgment is pending. */
function editor(element: ReactNode) {
  return contributor(<RequireWriteAccess>{element}</RequireWriteAccess>);
}

function administrator(element: ReactNode) {
  return <RequireRole role="administrator">{element}</RequireRole>;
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
