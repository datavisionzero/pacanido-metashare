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
import { ProfilePage } from '../screens/admin/catalog/ProfilePage';
import { RequirementsPage } from '../screens/admin/catalog/RequirementsPage';
import { StoragePage } from '../screens/admin/storage/StoragePage';
import { BrowsePage } from '../screens/browse/BrowsePage';
import { ContributionsPage } from '../screens/contributions/ContributionsPage';
import { PreviewPage } from '../screens/contributions/PreviewPage';
import { RevisionPage } from '../screens/contributions/RevisionPage';
import { SubmissionPage } from '../screens/contributions/SubmissionPage';
import { AddPage, AddReactivationPage, AddRecordPage } from '../screens/editor/AddPages';
import { PublicDocumentPage } from '../screens/documents/PublicDocumentPage';
import { DraftEditorPage, EditRecordPage } from '../screens/editor/EditPages';
import { HelpDocumentPage } from '../screens/help/HelpDocumentPage';
import { HelpPage } from '../screens/help/HelpPage';
import { ConnectPacanidoGuide } from '../screens/help/ConnectPacanidoGuide';
import { PendingAcknowledgmentsPage } from '../screens/help/PendingAcknowledgmentsPage';
import { CorrectionGuide, FeedbackGuide, IdentifyGuide } from '../screens/help/TaskGuidePages';
import { HomePage } from '../screens/home/HomePage';
import { IdentifyPage } from '../screens/identify/IdentifyPage';
import { JoinPage } from '../screens/join/JoinPage';
import { useFragmentToken } from '../screens/join/useFragmentToken';
import { AcknowledgmentStepPage } from '../screens/limited/AcknowledgmentStepPage';
import { DeletionPendingPage } from '../screens/limited/DeletionPendingPage';
import { EnrollmentStepPage } from '../screens/limited/EnrollmentStepPage';
import { UnknownStepPage } from '../screens/limited/UnknownStepPage';
import { VerificationStepPage } from '../screens/limited/VerificationStepPage';
import { MemberDetailPage } from '../screens/admin/members/MemberDetailPage';
import { MembersPage } from '../screens/admin/members/MembersPage';
import { ForgotPasswordPage } from '../screens/recovery/ForgotPasswordPage';
import { ResetPasswordPage } from '../screens/recovery/ResetPasswordPage';
import { SecondFactorPage } from '../screens/signin/SecondFactorPage';
import { NotAvailableYet } from '../screens/NotAvailableYet';
import { NotFoundPage } from '../screens/NotFoundPage';
import { NotificationsPage } from '../screens/notifications/NotificationsPage';
import { AnnouncementPage, AnnouncementsPage } from '../screens/community/AnnouncementsPage';
import { MemberProfilePage } from '../screens/community/MemberProfilePage';
import {
  AdminMessagesPage,
  ConversationPage,
  MessagesPage,
} from '../screens/community/MessagesPages';
import { NotificationSettingsPage } from '../screens/community/NotificationSettingsPage';
import { HashBlocksPage } from '../screens/hashes/HashBlocksPage';
import { HashHistoryPage } from '../screens/hashes/HashHistoryPage';
import { MatchCleanupPage } from '../screens/hashes/MatchCleanupPage';
import { MatchReportPage } from '../screens/hashes/MatchReportPage';
import { MatchReportsPage } from '../screens/hashes/MatchReportsPage';
import { OwnMatchReportPage, OwnMatchReportsPage } from '../screens/hashes/OwnMatchReports';
import { RecordPage } from '../screens/record/RecordPage';
import { ContentReportPage } from '../screens/reports/ContentReportPage';
import { ContentReportsPage } from '../screens/reports/ContentReportsPage';
import { InspectRecordPage } from '../screens/reports/InspectRecordPage';
import { OwnContentReportPage, OwnContentReportsPage } from '../screens/reports/OwnContentReports';
import { ArchivePage } from '../screens/archive/ArchivePage';
import { ArchivedRecordPage } from '../screens/archive/ArchivedRecordPage';
import { MergePage } from '../screens/archive/MergePage';
import { RecordHistoryPage } from '../screens/archive/RecordHistoryPage';
import { ReviewQueuePage } from '../screens/review/ReviewQueuePage';
import { ReviewSubmissionPage } from '../screens/review/ReviewSubmissionPage';
import { SetupWizard } from '../screens/setup/SetupWizard';
import { SignInPage } from '../screens/signin/SignInPage';
import { VerifyEmailPage } from '../screens/verify/VerifyEmailPage';
import { COLLECTIONS } from '../lib/records';
import { ACCOUNT_PATH, API_ACCESS_PATH } from './navigation';
import type { SessionStep } from './nextStep';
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
 * same path opens after sign-in. Registration, email verification, password recovery, and the public
 * community documents have their own routes.
 */
export function SignedOutRoutes() {
  return (
    <Routes>
      <Route path="/join" element={<JoinPage />} />
      <Route path="/verify-email" element={<VerifyEmailPage frame="public" />} />
      <Route path="/help/documents/:kind" element={<PublicDocumentPage />} />
      <Route path="/forgot-password" element={<ForgotPasswordPage />} />
      <Route path="/reset-password" element={<ResetPasswordPage />} />
      <Route path="/setup" element={<Navigate to="/" replace />} />
      <Route path="*" element={<SignInPage />} />
    </Routes>
  );
}

/**
 * The password was accepted and the second factor is missing: the second step renders in place of any requested
 * path, so the same path opens once the sign-in is complete. The emailed reset link keeps working.
 */
export function SecondFactorRoutes() {
  return (
    <Routes>
      <Route path="/reset-password" element={<ResetPasswordPage />} />
      <Route path="*" element={<SecondFactorPage />} />
    </Routes>
  );
}

/**
 * A limited session: the member is signed in but must complete one step first, such as setting up two-factor
 * authentication, verifying an email address, acknowledging documents, or deciding about a pending deletion. Every
 * other path shows that step; the verification and reset links keep working.
 */
export function LimitedRoutes({ step }: { step: Exclude<SessionStep, 'two_factor_code'> }) {
  return (
    <Routes>
      <Route path="/verify-email" element={<VerifyEmailPage frame="limited" />} />
      <Route path="/reset-password" element={<ResetPasswordPage />} />
      <Route path="/setup" element={<Navigate to="/" replace />} />
      <Route path="*" element={<LimitedStep step={step} />} />
    </Routes>
  );
}

function LimitedStep({ step }: { step: Exclude<SessionStep, 'two_factor_code'> }) {
  switch (step) {
    case 'two_factor_enrollment':
      return <EnrollmentStepPage />;
    case 'email_verification':
      return <VerificationStepPage />;
    case 'acknowledgment':
      return <AcknowledgmentStepPage />;
    case 'deletion_pending':
      return <DeletionPendingPage />;
    default:
      return <UnknownStepPage />;
  }
}

/** Signed in: the app shell with every destination. */
export function SignedInRoutes() {
  return (
    <Routes>
      {/* An emailed reset link opened in a signed-in browser; the reset ends this session too. */}
      <Route path="reset-password" element={<ResetPasswordPage />} />
      <Route path="forgot-password" element={<Navigate to="/account" replace />} />
      <Route element={<AppShell />}>
        <Route index element={<HomePage />} />
        <Route path="search" element={<SearchRedirect />} />
        <Route path="identify" element={<IdentifyPage />} />
        <Route path="browse" element={<Navigate to="/browse/videos" replace />} />
        <Route path="browse/:collection" element={<BrowsePage />} />
        {COLLECTIONS.map(({ id }) => (
          <Route key={id} path={`${id}/:id`} element={<RecordPage />} />
        ))}
        {COLLECTIONS.map(({ id }) => (
          <Route key={`${id}-edit`} path={`${id}/:id/edit`} element={editor(<EditRecordPage />)} />
        ))}
        {COLLECTIONS.map(({ id }) => (
          <Route
            key={`${id}-history`}
            path={`${id}/:id/history`}
            element={<RecordHistoryPage collection={id} />}
          />
        ))}
        <Route path="add" element={editor(<AddPage />)} />
        <Route path="add/reactivation" element={editor(<AddReactivationPage />)} />
        <Route path="add/:type" element={editor(<AddRecordPage />)} />
        <Route path="contributions" element={contributor(<ContributionsPage />)} />
        <Route path="contributions/drafts/:draftId" element={editor(<DraftEditorPage />)} />
        <Route path="contributions/drafts/:draftId/preview" element={editor(<PreviewPage />)} />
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
        {/* OSHash matches: the member's own reports (every role can report) and their review. */}
        <Route path="contributions/match-reports" element={<OwnMatchReportsPage />} />
        <Route path="contributions/match-reports/:reportId" element={<OwnMatchReportPage />} />
        <Route path="review/hash-reports" element={moderator(<MatchReportsPage />)} />
        <Route path="review/hash-reports/:associationId" element={moderator(<MatchReportPage />)} />
        <Route path="review/blocked-hashes" element={moderator(<HashBlocksPage />)} />
        <Route path="review/hash-history" element={moderator(<HashHistoryPage />)} />
        <Route path="review/match-cleanup" element={moderator(<MatchCleanupPage />)} />
        {/* Community content reports: the member's own reports (every role), catalog review, and profile reports. */}
        <Route path="contributions/content-reports" element={<OwnContentReportsPage />} />
        <Route path="contributions/content-reports/:reportId" element={<OwnContentReportPage />} />
        <Route
          path="review/content-reports"
          element={moderator(<ContentReportsPage area="catalog" />)}
        />
        <Route
          path="review/content-reports/records/:recordId"
          element={moderator(<InspectRecordPage />)}
        />
        <Route
          path="review/content-reports/:subjectKey"
          element={moderator(<ContentReportPage area="catalog" />)}
        />
        <Route
          path="admin/profile-reports"
          element={administrator(<ContentReportsPage area="profiles" />)}
        />
        <Route
          path="admin/profile-reports/:subjectKey"
          element={administrator(<ContentReportPage area="profiles" />)}
        />
        {/* Archival, reactivation, and merges of published duplicates. */}
        <Route path="review/archive" element={moderator(<ArchivePage />)} />
        <Route path="review/archive/:recordId" element={moderator(<ArchivedRecordPage />)} />
        <Route path="review/merge" element={moderator(<MergePage />)} />
        <Route path="notifications" element={<NotificationsPage />} />
        <Route path="account/notifications" element={<NotificationSettingsPage />} />
        <Route path="members/:username" element={<MemberProfilePage />} />
        <Route path="announcements" element={<AnnouncementsPage />} />
        <Route path="announcements/:announcementId" element={<AnnouncementPage />} />
        <Route path="messages" element={<MessagesPage />} />
        <Route path="messages/:conversationId" element={<ConversationPage admin={false} />} />
        <Route path="admin/messages" element={administrator(<AdminMessagesPage />)} />
        <Route
          path="admin/messages/:conversationId"
          element={administrator(<ConversationPage admin />)}
        />
        <Route path={API_ACCESS_PATH.slice(1)} element={<ApiAccessPage />} />
        {/* Membership: account, help and community documents, and administration. */}
        <Route path={ACCOUNT_PATH.slice(1)} element={<AccountPage />} />
        <Route path="verify-email" element={<VerifyEmailPage frame="shell" />} />
        <Route path="help" element={<HelpPage />} />
        <Route path="help/acknowledgments" element={<PendingAcknowledgmentsPage />} />
        <Route path="help/connect-pacanido" element={<ConnectPacanidoGuide />} />
        <Route path="help/identify-a-file" element={<IdentifyGuide />} />
        <Route path="help/contribute-a-correction" element={<CorrectionGuide />} />
        <Route path="help/respond-to-feedback" element={<FeedbackGuide />} />
        <Route path="help/documents/:kind" element={<HelpDocumentPage />} />
        <Route path="admin" element={administrator(<AdminHomePage />)} />
        <Route path="admin/members" element={administrator(<MembersPage />)} />
        <Route path="admin/members/:memberId" element={administrator(<MemberDetailPage />)} />
        <Route path="admin/invitations" element={administrator(<InvitationsPage />)} />
        <Route path="admin/settings/:groupId?" element={administrator(<SettingsPage />)} />
        <Route path="admin/storage" element={administrator(<StoragePage />)} />
        <Route path="admin/documents" element={administrator(<DocumentsAdminPage />)} />
        <Route path="admin/documents/:kind" element={administrator(<DocumentEditorPage />)} />
        <Route path="admin/audit-log" element={administrator(<AuditLogPage />)} />
        <Route path="admin/metadata-profile" element={administrator(<ProfilePage />)} />
        <Route path="admin/catalog/requirements" element={administrator(<RequirementsPage />)} />
        {/* Earlier paths of the profile editor keep working. */}
        <Route path="admin/catalog" element={<Navigate to="/admin/metadata-profile" replace />} />
        <Route
          path="admin/catalog/profile"
          element={<Navigate to="/admin/metadata-profile" replace />}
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

/** A Contributor screen that makes changes: paused while an acknowledgment is pending. */
function editor(element: ReactNode) {
  return contributor(<RequireWriteAccess>{element}</RequireWriteAccess>);
}

function moderator(element: ReactNode) {
  return <RequireRole role="moderator">{element}</RequireRole>;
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
