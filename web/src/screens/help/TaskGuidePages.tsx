import { PageTitle } from '../../app/shell/PageTitle';
import type { ReactNode } from 'react';
import { Link } from 'react-router';
import { ArrowLeft } from 'lucide-react';
import { useDocumentTitle } from '../../app/useSession';
import './Help.css';

/** The frame of a short walkthrough: a way back to Help, a heading, an introduction, and numbered steps. */
function TaskGuide({
  title,
  intro,
  steps,
  children,
}: {
  title: string;
  intro: ReactNode;
  steps: readonly { heading: string; body: ReactNode }[];
  children?: ReactNode;
}) {
  useDocumentTitle(title);
  return (
    <div className="page page-narrow help-guide">
      <Link to="/help" className="quiet-link help-back">
        <ArrowLeft aria-hidden="true" /> Help &amp; community rules
      </Link>
      <PageTitle help={intro}>{title}</PageTitle>
      {steps.map((step, index) => (
        <section key={step.heading} className="section" aria-label={step.heading}>
          <h2>
            {index + 1}. {step.heading}
          </h2>
          {step.body}
        </section>
      ))}
      {children}
    </div>
  );
}

/** Help → Identify a file. */
export function IdentifyGuide() {
  return (
    <TaskGuide
      title="Identify a file"
      intro="Find the video a file on your device belongs to. Your browser calculates the file’s OSHash. The file, its name, and its folder stay on your device."
      steps={[
        {
          heading: 'Choose the file',
          body: (
            <p>
              Open <Link to="/identify">Identify a video</Link> and choose or drop the video file.
              Large files take a moment. You can cancel while the fingerprint is calculated.
            </p>
          ),
        },
        {
          heading: 'Check a match',
          body: (
            <p>
              Under <strong>Match found</strong>, compare the video and version with your file. If
              they agree, choose <strong>Confirm match</strong>. If the file belongs to another
              video, choose <strong>Report incorrect match</strong> and explain why. A reviewer
              decides the report, and you are told the outcome.
            </p>
          ),
        },
        {
          heading: 'When nothing matches',
          body: (
            <p>
              Under <strong>No published match</strong>, search for the video by its title.
              Contributors can add their file to the video they find, or propose a new video with
              this file. Readers can find the video but cannot add files.
            </p>
          ),
        },
      ]}
    />
  );
}

/** Help → Contribute a correction. */
export function CorrectionGuide() {
  return (
    <TaskGuide
      title="Contribute a correction"
      intro="Fix or complete a record. Nothing you change is published until your submission is approved."
      steps={[
        {
          heading: 'Open the editor',
          body: (
            <p>
              Open the record and choose <strong>Edit</strong>. Your work is saved as a private
              draft a few seconds after each change. You can also choose{' '}
              <strong>Save as Draft</strong> or press Ctrl+S (⌘S on a Mac). Find your drafts under{' '}
              <Link to="/contributions">My contributions</Link>.
            </p>
          ),
        },
        {
          heading: 'Link people, studios, and classifications',
          body: (
            <p>
              Search in the field and select the right record. When several records match, the list
              shows details that tell them apart. If the record is missing, propose a new one. It is
              published only together with your submission.
            </p>
          ),
        },
        {
          heading: 'Preview and submit',
          body: (
            <p>
              Choose <strong>Preview changes</strong> to compare your version with the published
              one, then <strong>Submit for review</strong>. The submission page shows its status and
              what happens next.
            </p>
          ),
        },
      ]}
    >
      <p className="text-meta">
        Not sure whether a change is welcome? Read the community documents on{' '}
        <Link to="/help">Help &amp; community rules</Link>. Your draft stays where you left it.
      </p>
    </TaskGuide>
  );
}

/** Help → Respond to feedback. */
export function FeedbackGuide() {
  return (
    <TaskGuide
      title="Respond to feedback"
      intro="A reviewer can request changes instead of rejecting a submission. Your submission stays open until the correction deadline."
      steps={[
        {
          heading: 'Read the request',
          body: (
            <p>
              You get a notification when a reviewer requests changes. Open it, or find the
              submission under <Link to="/contributions">My contributions</Link>. The page shows the
              reviewer’s reason and the deadline.
            </p>
          ),
        },
        {
          heading: 'Ask or answer if needed',
          body: (
            <p>
              Comments on the submission are optional. Use <strong>Send reply</strong> when
              something is unclear. Only you and the reviewers can read them.
            </p>
          ),
        },
        {
          heading: 'Revise before the deadline',
          body: (
            <p>
              Choose <strong>Revise and resubmit</strong>, make the changes, then choose{' '}
              <strong>Preview changes</strong> and <strong>Submit for review</strong>. Without a
              revision the submission closes when the deadline passes, and nothing is published. If
              you no longer want the change, choose <strong>Withdraw</strong>.
            </p>
          ),
        },
      ]}
    />
  );
}
