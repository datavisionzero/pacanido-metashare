import { useState, type SubmitEvent } from 'react';
import { isApiError, useConfirmMatch, type FileVersion, type FilledField } from '../../api';
import { Button, Checkbox, Dialog, Notice, TextField, useToast } from '../../components';
import { formatCount } from '../../lib/format';
import type { LocalFileDetails } from '../../lib/oshash';
import { confirmationBody, missingDetails, type DetailValues } from './confirmation';
import { VersionSummary } from './VersionList';

type DetailKey = 'fileSize' | 'width' | 'height' | 'durationSeconds';

const DETAIL_IDS: Record<DetailKey, string> = {
  fileSize: 'confirm-file-size',
  width: 'confirm-width',
  height: 'confirm-height',
  durationSeconds: 'confirm-duration',
};

const FILLED_LABELS: Record<FilledField, string> = {
  fileSize: 'file size',
  resolution: 'resolution',
  durationSeconds: 'duration',
};

type Values = DetailValues;
const EMPTY: Values = { fileSize: '', width: '', height: '', durationSeconds: '' };

interface ConfirmMatchDialogProps {
  open: boolean;
  videoId: string;
  title: string;
  version: FileVersion | null;
  onClose: () => void;
  /**
   * Details the browser read from the member's local file. They prefill the form; nothing is sent
   * unless the member also ticks the consent box.
   */
  prefill?: LocalFileDetails | null;
  /** Called once the share stored this member's new confirmation. */
  onConfirmed?: () => void;
}

function prefillValues(details: LocalFileDetails | null | undefined): Values {
  if (!details) return EMPTY;
  const text = (value: number | undefined) => (value === undefined ? '' : String(value));
  return {
    fileSize: text(details.fileSize),
    width: text(details.width),
    height: text(details.height),
    durationSeconds: text(details.durationSeconds),
  };
}

/**
 * Confirms that the member checked a file and that its OSHash belongs to this version. Technical details of the file
 * are sent only with the member's explicit consent, and only those the version is still missing.
 */
export function ConfirmMatchDialog({
  open,
  videoId,
  title,
  version,
  onClose,
  prefill,
  onConfirmed,
}: ConfirmMatchDialogProps) {
  const confirm = useConfirmMatch(videoId);
  const toast = useToast();
  const [consent, setConsent] = useState(false);
  const [values, setValues] = useState<Values>(() => prefillValues(prefill));
  const [errors, setErrors] = useState<Partial<Record<DetailKey, string>>>({});
  const [refusal, setRefusal] = useState<{ title: string; message: string } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  if (!version) return null;
  const missing = missingDetails(version);
  const canFill = missing.fileSize || missing.resolution || missing.durationSeconds;

  const close = () => {
    confirm.reset();
    setConsent(false);
    setValues(prefillValues(prefill));
    setErrors({});
    setRefusal(null);
    setProblem(null);
    onClose();
  };

  const update = (key: DetailKey) => (event: { target: { value: string } }) => {
    const value = event.target.value;
    setValues((current) => ({ ...current, [key]: value }));
    setErrors((current) => ({ ...current, [key]: undefined }));
  };

  const validate = (): Partial<Record<DetailKey, string>> => {
    if (!consent) return {};
    const found: Partial<Record<DetailKey, string>> = {};
    for (const key of Object.keys(DETAIL_IDS) as DetailKey[]) {
      const raw = values[key].trim();
      if (raw && !(Number.isFinite(Number(raw)) && Number(raw) > 0)) {
        found[key] = 'Enter a number greater than 0, or leave it blank.';
      }
    }
    if (missing.resolution && (values.width.trim() === '') !== (values.height.trim() === '')) {
      found[values.width.trim() === '' ? 'width' : 'height'] =
        'Enter the resolution as width and height together.';
    }
    return found;
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const found = validate();
    setErrors(found);
    setProblem(null);
    const first = (Object.keys(DETAIL_IDS) as DetailKey[]).find((key) => found[key]);
    if (first) {
      document.getElementById(DETAIL_IDS[first])?.focus();
      return;
    }
    confirm.mutate(
      { versionId: version.id, body: confirmationBody(version, consent, values) },
      {
        onSuccess: (result) => {
          if (result.outcome === 'already_confirmed') {
            setRefusal({
              title: 'You already confirmed this match',
              message:
                'Your confirmation counts once, whichever app or key you use. Nothing changed.',
            });
            return;
          }
          onConfirmed?.();
          const filled = result.filledFields.map((field) => FILLED_LABELS[field]);
          toast.show({
            message: `Match confirmed. It now has ${formatCount(result.version.confirmations, 'confirmation')}.${
              filled.length > 0 ? ` Added the ${filled.join(', ')}.` : ''
            }`,
          });
          close();
        },
        onError: (error) => {
          if (isApiError(error) && error.code === 'own_match') {
            setRefusal({ title: 'You supplied this match', message: error.message });
            return;
          }
          if (isApiError(error) && error.code === 'match_not_found') {
            setRefusal({ title: 'This match is no longer published', message: error.message });
            return;
          }
          const fields = isApiError(error) ? error.fields : [];
          const mapped: Partial<Record<DetailKey, string>> = {};
          for (const field of fields) {
            if (field.field in DETAIL_IDS) mapped[field.field as DetailKey] ??= field.message;
          }
          setErrors(mapped);
          if (Object.keys(mapped).length === 0) {
            setProblem(isApiError(error) ? error.message : 'The match could not be confirmed.');
          }
        },
      },
    );
  };

  if (refusal) {
    return (
      <Dialog
        open={open}
        onClose={close}
        title={refusal.title}
        size="small"
        footer={
          <Button variant="primary" onClick={close} data-autofocus>
            Done
          </Button>
        }
      >
        <p className="dialog-text">{refusal.message}</p>
      </Dialog>
    );
  }

  return (
    <Dialog
      open={open}
      onClose={close}
      title="Confirm this match?"
      description={
        <p>
          Confirm only if you checked a file of <strong>{title}</strong> yourself and its OSHash is
          the one below. Looking a file up does not count as a confirmation.
        </p>
      }
      dismissible={!confirm.isPending}
    >
      <form className="stack" noValidate onSubmit={submit}>
        <div className="version">
          <VersionSummary version={version} />
        </div>
        {canFill && (
          <div className="stack">
            <Checkbox
              id="confirm-consent"
              label="Also share technical details of my file"
              description="Optional. Only details this version is missing are filled in, without review. Nothing is sent unless you choose this."
              checked={consent}
              onChange={(event) => setConsent(event.target.checked)}
            />
            {consent && (
              <div className="version-details-grid">
                {missing.resolution && (
                  <>
                    <TextField
                      id={DETAIL_IDS.width}
                      label="Width (pixels)"
                      optional
                      inputMode="numeric"
                      value={values.width}
                      onChange={update('width')}
                      error={errors.width}
                    />
                    <TextField
                      id={DETAIL_IDS.height}
                      label="Height (pixels)"
                      optional
                      inputMode="numeric"
                      value={values.height}
                      onChange={update('height')}
                      error={errors.height}
                    />
                  </>
                )}
                {missing.durationSeconds && (
                  <TextField
                    id={DETAIL_IDS.durationSeconds}
                    label="Duration (seconds)"
                    optional
                    inputMode="decimal"
                    value={values.durationSeconds}
                    onChange={update('durationSeconds')}
                    error={errors.durationSeconds}
                  />
                )}
                {missing.fileSize && (
                  <TextField
                    id={DETAIL_IDS.fileSize}
                    label="File size (bytes)"
                    optional
                    inputMode="numeric"
                    value={values.fileSize}
                    onChange={update('fileSize')}
                    error={errors.fileSize}
                  />
                )}
              </div>
            )}
          </div>
        )}
        {problem && <Notice tone="danger">{problem}</Notice>}
        <div className="dialog-footer">
          <Button variant="secondary" onClick={close} disabled={confirm.isPending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" loading={confirm.isPending} data-autofocus>
            Confirm match
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
