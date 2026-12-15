import type { Bootstrap, NextStep } from '../api';

/** A limited session whose step this web app does not know yet. */
export type SessionStep = NextStep | 'unknown';

const STEP_OF_LIMITED_REASON: Record<string, NextStep> = {
  two_factor_enrollment_required: 'two_factor_enrollment',
  email_verification_required: 'email_verification',
  acknowledgment_required: 'acknowledgment',
  deletion_pending: 'deletion_pending',
};

const KNOWN_STEPS: ReadonlySet<string> = new Set<NextStep>([
  'two_factor_code',
  'two_factor_enrollment',
  'email_verification',
  'acknowledgment',
  'deletion_pending',
]);

/**
 * The step the browser must complete before anything else, or null. The bootstrap's nextStep decides; the access
 * state's limitedTo is the fallback for a server that does not send it.
 */
export function sessionStep(bootstrap: Bootstrap): SessionStep | null {
  const next = bootstrap.nextStep;
  if (next) return KNOWN_STEPS.has(next) ? next : 'unknown';
  if (!bootstrap.session) return null;
  const limitedTo = bootstrap.access?.limitedTo;
  if (!limitedTo) return null;
  return STEP_OF_LIMITED_REASON[limitedTo] ?? 'unknown';
}
