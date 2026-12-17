import { useId, useState, type SubmitEvent } from 'react';
import { useSuspendMember, type MemberDetail, type OpenSubmissionsPolicy } from '../../../api';
import { memberName } from '../../../app/useSession';
import {
  DateField,
  Button,
  Checkbox,
  Dialog,
  Notice,
  RadioGroup,
  TextField,
} from '../../../components';
import { fieldMessage, securityErrorMessage } from '../../account/security/securityMessages';
import { isoToLocalInput, localInputToIso, localTimeZone } from './memberLabels';

type Duration = 'lifted' | 'until';

interface SuspendDialogProps {
  member: MemberDetail;
  onClose: () => void;
  onSuspended: (member: MemberDetail) => void;
}

/**
 * Suspends a member until a time in the Administrator's time zone or until lifted. The dialog mounts fresh for every
 * suspension, so "close all open submissions" is preselected every time and permanent key revocation never is.
 */
export function SuspendDialog({ member, onClose, onSuspended }: SuspendDialogProps) {
  const suspend = useSuspendMember();
  const formId = useId();
  const name = memberName(member);
  const zone = localTimeZone();
  const [duration, setDuration] = useState<Duration>('lifted');
  const [initialEnd] = useState(() =>
    isoToLocalInput(new Date(Date.now() + 7 * 24 * 60 * 60 * 1000)),
  );
  const [day, setDay] = useState(initialEnd.slice(0, 10));
  const [time, setTime] = useState(initialEnd.slice(11));
  const [openSubmissions, setOpenSubmissions] = useState<OpenSubmissionsPolicy>('close');
  const [revokeKeys, setRevokeKeys] = useState(false);
  const [untilError, setUntilError] = useState<string | null>(null);

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    let untilIso: string | null = null;
    if (duration === 'until') {
      untilIso = localInputToIso(day + 'T' + time);
      if (!untilIso) {
        setUntilError('Enter the date and time the suspension ends.');
        return;
      }
      if (Date.parse(untilIso) <= Date.now()) {
        setUntilError('Choose a time in the future.');
        return;
      }
    }
    setUntilError(null);
    suspend.mutate(
      { id: member.id, request: { until: untilIso, openSubmissions, revokeApiKeys: revokeKeys } },
      { onSuccess: onSuspended },
    );
  };

  const serverUntilError = fieldMessage(suspend.error, 'until');
  const otherError = suspend.isError && !serverUntilError ? suspend.error : null;

  return (
    <Dialog
      open
      onClose={onClose}
      title={`Suspend ${name}?`}
      dismissible={!suspend.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={suspend.isPending}>
            Cancel
          </Button>
          <Button type="submit" form={formId} variant="danger" loading={suspend.isPending}>
            Suspend {name}
          </Button>
        </>
      }
    >
      <form id={formId} noValidate onSubmit={submit} className="member-dialog-form">
        <p className="dialog-text">
          {name} is signed out at once and their API keys stop working until the suspension ends.
          Published contributions stay in the catalog, and their matches keep counting.
        </p>
        <div>
          <RadioGroup
            legend="How long"
            name="suspension-duration"
            value={duration}
            onChange={setDuration}
            options={[
              { value: 'lifted', label: 'Until I lift it' },
              { value: 'until', label: 'Until a date and time' },
            ]}
          />
          {duration === 'until' && (
            <div className="member-until">
              <DateField
                label="Ends on"
                min="today"
                required
                value={day}
                onChange={(next) => {
                  setDay(next);
                  setUntilError(null);
                }}
              />
              <TextField
                id="suspension-until"
                label={`Ends at (${zone})`}
                type="time"
                value={time}
                onChange={(event) => {
                  setTime(event.target.value);
                  setUntilError(null);
                }}
                error={untilError ?? serverUntilError}
              />
            </div>
          )}
        </div>
        <RadioGroup
          legend="Open submissions"
          name="suspension-open-submissions"
          value={openSubmissions}
          onChange={setOpenSubmissions}
          options={[
            {
              value: 'close',
              label: 'Close all open submissions',
              description:
                'Closes them now, cancels their deadlines, and releases their record locks.',
            },
            {
              value: 'keep',
              label: 'Keep open for manual review',
              description:
                'Automatic approval stops. Record locks and deadlines for requested corrections stay.',
            },
          ]}
        />
        <Checkbox
          label="Also revoke all API keys permanently"
          description={
            member.activeApiKeys > 0
              ? `For example after an account takeover. ${name} has ${member.activeApiKeys} active ${member.activeApiKeys === 1 ? 'key' : 'keys'}; revoked keys stay invalid after the suspension. Without this, the keys work again when it ends.`
              : 'For example after an account takeover. Without this, the keys work again when the suspension ends.'
          }
          checked={revokeKeys}
          onChange={(event) => setRevokeKeys(event.target.checked)}
        />
        {otherError ? <Notice tone="danger">{securityErrorMessage(otherError)}</Notice> : null}
      </form>
    </Dialog>
  );
}
