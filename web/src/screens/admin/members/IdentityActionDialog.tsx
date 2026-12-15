import { useState } from 'react';
import {
  useIssueRecoveryCode,
  useResetMemberTwoFactor,
  type IssuedRecoveryCode,
  type MemberDetail,
} from '../../../api';
import { memberName } from '../../../app/useSession';
import { Button, Checkbox, CopyField, Dialog, Notice, useToast } from '../../../components';
import { formatDateTime } from '../../../lib/format';
import { securityErrorMessage } from '../../account/security/securityMessages';

interface IdentityActionDialogProps {
  member: MemberDetail;
  action: 'code' | 'reset';
  onClose: () => void;
}

/**
 * Assisted recovery: a temporary recovery code or a separate 2FA reset. Each needs the Administrator's own statement
 * that they verified the member's identity independently, and each is audited. The issued code lives only in this
 * dialog's state and is shown once.
 */
export function IdentityActionDialog({ member, action, onClose }: IdentityActionDialogProps) {
  const issue = useIssueRecoveryCode();
  const reset = useResetMemberTwoFactor();
  const toast = useToast();
  const name = memberName(member);
  const [verified, setVerified] = useState(false);
  const [issued, setIssued] = useState<IssuedRecoveryCode | null>(null);
  const pending = issue.isPending || reset.isPending;
  const error = action === 'code' ? issue.error : reset.error;

  if (issued) {
    return (
      <Dialog
        open
        onClose={onClose}
        title={`Recovery code for ${name}`}
        size="small"
        footer={
          <Button variant="primary" onClick={onClose}>
            Done
          </Button>
        }
      >
        <div className="member-dialog-form">
          <Notice tone="warning" title="Shown only once">
            Give this code to {name} through a channel you trust. It works once, until{' '}
            {formatDateTime(issued.expiresAt)}.
          </Notice>
          <CopyField label="Temporary recovery code" value={issued.code} secret />
          <p className="text-meta">
            {name} enters it with their username under “Forgot your password?” on the sign-in page
            and chooses a new password. Their two-factor authentication stays in place.
          </p>
        </div>
      </Dialog>
    );
  }

  const confirm = () => {
    if (action === 'code') {
      issue.mutate(member.id, { onSuccess: setIssued });
    } else {
      reset.mutate(member.id, {
        onSuccess: () => {
          toast.show({
            message: `${name}'s two-factor authentication was reset.`,
            tone: 'success',
          });
          onClose();
        },
      });
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={
        action === 'code'
          ? `Issue a recovery code for ${name}?`
          : `Reset ${name}'s two-factor authentication?`
      }
      size="small"
      dismissible={!pending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={pending}>
            Cancel
          </Button>
          <Button
            variant={action === 'reset' ? 'danger' : 'primary'}
            onClick={confirm}
            loading={pending}
            disabled={!verified}
          >
            {action === 'code' ? 'Issue code' : 'Reset two-factor authentication'}
          </Button>
        </>
      }
    >
      <div className="member-dialog-form">
        {action === 'code' ? (
          <p className="dialog-text">
            You get a single-use code that lets {name} set a new password within 24 hours. Use it
            only when {name} has no personal recovery code and cannot reset the password by email.
          </p>
        ) : (
          <div className="dialog-text">
            <p>
              {name}&apos;s authenticator app and backup codes stop working at once, and {name} is
              signed out everywhere.
            </p>
            <p>
              {member.twoFactorRequired
                ? `This share requires two-factor authentication for ${name}, so they must set it up again before they can use the share.`
                : `${name} can then sign in with the password alone and set up two-factor authentication again.`}
            </p>
          </div>
        )}
        <Checkbox
          label={`I verified ${name}'s identity independently`}
          description="Without that verification, deny the request. This decision is recorded in the audit log."
          checked={verified}
          onChange={(event) => setVerified(event.target.checked)}
        />
        {error ? <Notice tone="danger">{securityErrorMessage(error)}</Notice> : null}
      </div>
    </Dialog>
  );
}
