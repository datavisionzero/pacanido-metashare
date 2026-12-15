import { Link } from 'react-router';
import { Check, Circle, Megaphone, X } from 'lucide-react';
import {
  useAnnouncements,
  useDismissOnboarding,
  useMarkOnboardingStep,
  useOnboarding,
  type OnboardingStep,
} from '../../api';
import { Button, IconButton, useToast } from '../../components';
import { formatDate } from '../../lib/format';
import {
  ANNOUNCEMENTS_PATH,
  ONBOARDING_STEPS,
  announcementPath,
  communityErrorMessage,
} from './communityText';
import './Community.css';

/**
 * The home page's community block: the optional getting-started checklist until the member dismisses it or finishes
 * it, and the latest announcement. Dismissing never waives required steps such as acknowledgments.
 */
export function HomeCommunity() {
  return (
    <>
      <OnboardingChecklist />
      <LatestAnnouncement />
    </>
  );
}

export function OnboardingChecklist() {
  const onboarding = useOnboarding();
  const dismiss = useDismissOnboarding();
  const mark = useMarkOnboardingStep();
  const toast = useToast();
  const view = onboarding.data;
  if (!view || view.dismissed || view.steps.length === 0) return null;
  const done = view.steps.filter((step) => step.done).length;
  if (done === view.steps.length) return null;

  return (
    <section className="onboarding" aria-labelledby="onboarding-heading">
      <div className="onboarding-head">
        <div>
          <h2 id="onboarding-heading">Get started</h2>
          <p className="text-meta">
            {done} of {view.steps.length} done. Optional — pick what helps you.
          </p>
        </div>
        <IconButton
          label="Hide the checklist for good"
          icon={<X />}
          onClick={() =>
            dismiss.mutate(undefined, {
              onSuccess: () =>
                toast.show({
                  message: 'The checklist is hidden. Find these steps in Help.',
                  tone: 'info',
                }),
              onError: (error) =>
                toast.show({ message: communityErrorMessage(error), tone: 'danger' }),
            })
          }
          disabled={dismiss.isPending}
        />
      </div>
      <ol className="onboarding-steps">
        {view.steps.map((step) => (
          <StepItem
            key={step.key}
            step={step}
            marking={mark.isPending}
            onMark={() =>
              mark.mutate(
                { step: step.key, done: true },
                {
                  onError: (error) =>
                    toast.show({ message: communityErrorMessage(error), tone: 'danger' }),
                },
              )
            }
          />
        ))}
      </ol>
    </section>
  );
}

function StepItem({
  step,
  marking,
  onMark,
}: {
  step: OnboardingStep;
  marking: boolean;
  onMark: () => void;
}) {
  const text = ONBOARDING_STEPS[step.key];
  return (
    <li className={`onboarding-step${step.done ? ' onboarding-step-done' : ''}`}>
      {step.done ? (
        <Check aria-hidden="true" className="onboarding-icon" />
      ) : (
        <Circle aria-hidden="true" className="onboarding-icon" />
      )}
      <div className="onboarding-text">
        <strong>
          {text.title}
          {step.done && <span className="visually-hidden"> (done)</span>}
        </strong>
        <span className="text-secondary">{text.detail}</span>
      </div>
      {!step.done && (
        <div className="row onboarding-actions">
          <Link to={text.to}>{text.action}</Link>
          {step.manual && (
            <Button variant="quiet" size="small" onClick={onMark} disabled={marking}>
              Mark as done
            </Button>
          )}
        </div>
      )}
    </li>
  );
}

function LatestAnnouncement() {
  const announcements = useAnnouncements();
  const latest = announcements.data?.items[0];
  if (!latest) return null;
  return (
    <section className="home-announcement" aria-labelledby="announcement-heading">
      <Megaphone aria-hidden="true" className="onboarding-icon" />
      <div className="onboarding-text">
        <h2 id="announcement-heading" className="visually-hidden">
          Latest announcement
        </h2>
        <Link to={announcementPath(latest.id)} className="record-link">
          {latest.title}
        </Link>
        <span className="text-meta">
          {formatDate(latest.publishedAt)} · <Link to={ANNOUNCEMENTS_PATH}>All announcements</Link>
        </span>
      </div>
    </section>
  );
}
