import { PageTitle } from '../../app/shell/PageTitle';
import {
  useEffect,
  useEffectEvent,
  useId,
  useRef,
  useState,
  type DragEvent,
  type SubmitEvent,
} from 'react';
import { Link, useNavigate } from 'react-router';
import {
  CheckCheck,
  CircleCheck,
  FileVideo,
  Flag,
  Plus,
  RotateCcw,
  ScanSearch,
  Search,
  TriangleAlert,
  Upload,
  X,
} from 'lucide-react';
import {
  api,
  isApiError,
  useAddVersion,
  useRecord,
  useVideoList,
  type FileVersion,
  type IdentifyResult,
  type ProposedVersionInput,
  type VideoSummary,
} from '../../api';
import { hasRole } from '../../app/roles';
import { useDocumentTitle, useSignedInMember } from '../../app/useSession';
import {
  Badge,
  Button,
  ButtonLink,
  Checkbox,
  EmptyState,
  HelpTip,
  LoadingState,
  Notice,
  TextField,
  ListSearchField,
  ListCount,
  ScrollFooter,
} from '../../components';
import { formatCalendarDate, formatCount, formatDuration, formatFileSize } from '../../lib/format';
import {
  computeOshash,
  isOshash,
  looksLikeOshash,
  normalizeOshash,
  OSHASH_MIN_BYTES,
  OshashError,
  readLocalDetails,
  type LocalFileDetails,
  type OshashFailure,
} from '../../lib/oshash';
import { recordPath } from '../../lib/records';
import { ConfirmMatchDialog } from '../record/ConfirmMatchDialog';
import { ReportMatchDialog } from '../record/ReportMatchDialog';
import { VersionSummary } from '../record/VersionList';
import { clearHandedOffHash, handOffVersion, peekHandedOffHash } from './identifyHandoff';
import './Identify.css';

// Identify a video (vision: identifying and contributing). The browser reads the first and last
// 64 KiB of the chosen file, calculates the OSHash, and sends only that value in a request body.
// The hash, the file's details, and its name live in this page's state and are forgotten when the
// member leaves. A failed calculation or request is never shown as an unknown hash.

type Source = 'file' | 'pasted';

interface Checked {
  oshash: string;
  source: Source;
  /** Details read from the local file; absent for a pasted OSHash. */
  details: LocalFileDetails | null;
}

type Step =
  | { kind: 'start' }
  | { kind: 'reading'; read: number; total: number }
  | { kind: 'unusable'; reason: OshashFailure }
  | { kind: 'looking-up'; checked: Checked }
  | { kind: 'lookup-failed'; checked: Checked; message: string }
  | { kind: 'match'; checked: Checked; videoId: string; versionId: string }
  | { kind: 'no-match'; checked: Checked };

const REASSURANCE = 'Your file stays on this device. Only its fingerprint is sent.';

export function IdentifyPage() {
  useDocumentTitle('Identify a video');
  // An OSHash typed into a search field arrives in memory and is checked at once, so the member
  // does not paste it again.
  const [handedOff] = useState(peekHandedOffHash);
  const [step, setStep] = useState<Step>(() =>
    handedOff
      ? { kind: 'looking-up', checked: { oshash: handedOff, source: 'pasted', details: null } }
      : { kind: 'start' },
  );
  const reading = useRef<AbortController | null>(null);
  const lookup = useRef<AbortController | null>(null);

  // Leaving the page cancels any work in progress; the state, and the hash with it, is dropped.
  useEffect(
    () => () => {
      reading.current?.abort();
      lookup.current?.abort();
    },
    [],
  );

  // Asks the share; the step changes only when the answer arrives.
  const lookUp = (checked: Checked) => {
    lookup.current?.abort();
    const controller = new AbortController();
    lookup.current = controller;
    api.identify(checked.oshash, controller.signal).then(
      (result: IdentifyResult) => {
        if (controller.signal.aborted) return;
        setStep(
          result.outcome === 'match'
            ? { kind: 'match', checked, videoId: result.videoId, versionId: result.versionId }
            : { kind: 'no-match', checked },
        );
      },
      (error: unknown) => {
        if (controller.signal.aborted) return;
        setStep({
          kind: 'lookup-failed',
          checked,
          message:
            isApiError(error) && error.status !== 0
              ? error.status >= 500
                ? 'The share could not answer right now.'
                : error.message
              : 'The share could not be reached. Check your connection.',
        });
      },
    );
  };

  const identify = (checked: Checked) => {
    setStep({ kind: 'looking-up', checked });
    lookUp(checked);
  };

  const checkHandedOff = useEffectEvent(() => {
    if (!handedOff) return;
    clearHandedOffHash();
    lookUp({ oshash: handedOff, source: 'pasted', details: null });
  });
  useEffect(() => checkHandedOff(), []);

  const chooseFile = (file: File) => {
    reading.current?.abort();
    lookup.current?.abort();
    const controller = new AbortController();
    reading.current = controller;
    setStep({ kind: 'reading', read: 0, total: 2 });
    const work = async () => {
      const oshash = await computeOshash(file, {
        signal: controller.signal,
        onProgress: ({ read, total }) => {
          if (!controller.signal.aborted) setStep({ kind: 'reading', read, total });
        },
      });
      const details = await readLocalDetails(file);
      return { oshash, details };
    };
    work().then(
      ({ oshash, details }) => {
        if (controller.signal.aborted) return;
        identify({ oshash, source: 'file', details });
      },
      (error: unknown) => {
        if (controller.signal.aborted) return;
        setStep({
          kind: 'unusable',
          reason: error instanceof OshashError ? error.reason : 'unreadable',
        });
      },
    );
  };

  const cancelReading = () => {
    reading.current?.abort();
    setStep({ kind: 'start' });
  };

  const restart = () => {
    reading.current?.abort();
    lookup.current?.abort();
    setStep({ kind: 'start' });
  };

  return (
    <div className="page identify-page">
      <PageTitle>Identify a video</PageTitle>
      {step.kind === 'start' || step.kind === 'unusable' ? (
        <>
          {step.kind === 'unusable' && <UnusableFile reason={step.reason} />}
          <FileChooser onFile={chooseFile} />
          <PasteForm onHash={(oshash) => identify({ oshash, source: 'pasted', details: null })} />
        </>
      ) : step.kind === 'reading' ? (
        <section className="identify-panel" aria-labelledby="reading-heading">
          <h2 id="reading-heading">Calculating the fingerprint</h2>
          <p className="text-secondary">{REASSURANCE}</p>
          <progress
            className="identify-progress"
            max={step.total}
            value={step.read}
            aria-label="Calculating the fingerprint"
          />
          <div>
            <Button variant="secondary" icon={<X />} onClick={cancelReading}>
              Cancel
            </Button>
          </div>
        </section>
      ) : step.kind === 'looking-up' ? (
        <section className="identify-panel" aria-labelledby="lookup-heading">
          <h2 id="lookup-heading">Checking the catalog</h2>
          <LoadingState label="Checking the catalog" rows={2} />
        </section>
      ) : step.kind === 'lookup-failed' ? (
        <Notice
          tone="danger"
          title="The check did not finish"
          actions={
            <>
              <Button variant="primary" icon={<RotateCcw />} onClick={() => identify(step.checked)}>
                Try again
              </Button>
              <Button variant="secondary" onClick={restart}>
                Choose another file
              </Button>
            </>
          }
        >
          <p>
            {step.message} Nothing was decided about your file.{' '}
            {step.checked.source === 'file'
              ? 'Its fingerprint is kept on this page, so trying again does not read the file again.'
              : 'Your OSHash is kept on this page.'}
          </p>
        </Notice>
      ) : step.kind === 'match' ? (
        <MatchResult
          checked={step.checked}
          videoId={step.videoId}
          versionId={step.versionId}
          onRestart={restart}
        />
      ) : (
        <NoMatchResult checked={step.checked} onRestart={restart} />
      )}
    </div>
  );
}

function UnusableFile({ reason }: { reason: OshashFailure }) {
  return (
    <Notice
      tone="warning"
      title={reason === 'too_small' ? 'This file is too small' : 'This file could not be read'}
      actions={
        <ButtonLink to="/browse/videos" variant="secondary" icon={<Search />}>
          Search the catalog
        </ButtonLink>
      }
    >
      <p>
        {reason === 'too_small'
          ? `An OSHash needs at least ${OSHASH_MIN_BYTES.toLocaleString('en-US')} bytes. Videos are almost always larger, so check that you chose the video itself.`
          : 'The browser could not open it. It may have moved, be in use, or need permission. Try again or choose another copy.'}{' '}
        You can also find the video by its title.
      </p>
    </Notice>
  );
}

function FileChooser({ onFile }: { onFile: (file: File) => void }) {
  const inputId = useId();
  const input = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);

  const drop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setDragging(false);
    const file = event.dataTransfer.files[0];
    if (file) onFile(file);
  };

  return (
    <div
      className={dragging ? 'identify-drop identify-drop-active' : 'identify-drop'}
      onDragOver={(event) => {
        event.preventDefault();
        setDragging(true);
      }}
      onDragLeave={() => setDragging(false)}
      onDrop={drop}
      data-testid="identify-drop"
    >
      <FileVideo aria-hidden="true" className="identify-drop-icon" />
      <Button variant="primary" icon={<Upload />} onClick={() => input.current?.click()}>
        Choose a video file
      </Button>
      <input
        ref={input}
        id={inputId}
        type="file"
        accept="video/*,.mkv,.avi,.mp4,.m4v,.mov,.wmv,.webm,.ts,.mpg,.mpeg"
        className="visually-hidden"
        tabIndex={-1}
        aria-label="Video file"
        onChange={(event) => {
          const file = event.target.files?.[0];
          // Clear the input so the same file can be chosen again and no reference stays in the form.
          event.target.value = '';
          if (file) onFile(file);
        }}
      />
      <p className="identify-reassurance">{REASSURANCE}</p>
      <p className="text-meta">or drop the file here</p>
    </div>
  );
}

function PasteForm({ onHash }: { onHash: (oshash: string) => void }) {
  const [value, setValue] = useState('');
  const [error, setError] = useState<string | null>(null);
  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    const oshash = normalizeOshash(value);
    if (!isOshash(oshash)) {
      setError('An OSHash has exactly 16 characters from 0–9 and a–f.');
      document.getElementById('identify-oshash')?.focus();
      return;
    }
    onHash(oshash);
  };
  return (
    <details className="identify-paste">
      <summary>Paste an OSHash</summary>
      <form
        noValidate
        onSubmit={submit}
        className="identify-paste-form"
        aria-label="Paste an OSHash"
      >
        <div className="identify-paste-field">
          <TextField
            id="identify-oshash"
            label="OSHash"
            value={value}
            onChange={(event) => {
              setValue(event.target.value);
              setError(null);
            }}
            error={error ?? undefined}
            autoComplete="off"
            spellCheck={false}
          />
          <HelpTip label="What is an OSHash?">
            Your browser calculates a fingerprint using the file size and the first and last 64 KiB
            of your video. Only the resulting 16-character fingerprint is sent to the server. Your
            video, filename and local path remain on your device.
          </HelpTip>
        </div>
        <div>
          <Button type="submit" variant="secondary" icon={<ScanSearch />}>
            Check
          </Button>
        </div>
      </form>
    </details>
  );
}

function detailsText(details: LocalFileDetails | null | Partial<FileVersion>): string {
  if (!details) return '—';
  const parts: string[] = [];
  if (details.width && details.height) parts.push(`${details.width}×${details.height}`);
  if (details.durationSeconds) parts.push(formatDuration(details.durationSeconds));
  if (details.fileSize) parts.push(formatFileSize(details.fileSize));
  return parts.length > 0 ? parts.join(' · ') : '—';
}

function MatchResult({
  checked,
  videoId,
  versionId,
  onRestart,
}: {
  checked: Checked;
  videoId: string;
  versionId: string;
  onRestart: () => void;
}) {
  const record = useRecord(videoId);
  const [confirming, setConfirming] = useState(false);
  const [reporting, setReporting] = useState(false);
  // A confirmation made during this visit reads differently from one found stored (decision record 0026 #13).
  const [confirmedNow, setConfirmedNow] = useState(false);

  if (record.isPending) return <LoadingState label="Loading the video" rows={3} />;
  if (record.isError) {
    return (
      <Notice
        tone="danger"
        title="The matching video could not be loaded"
        actions={
          <>
            <Button variant="primary" icon={<RotateCcw />} onClick={() => void record.refetch()}>
              Try again
            </Button>
            <Button variant="secondary" onClick={onRestart}>
              Check another file
            </Button>
          </>
        }
      >
        <p>
          {isApiError(record.error) && record.error.status === 404
            ? 'It is no longer published.'
            : 'The share could not be reached.'}
        </p>
      </Notice>
    );
  }
  const view = record.data;
  const title = typeof view.document.title === 'string' ? view.document.title : 'Untitled video';
  const versions = view.versions ?? [];
  const index = versions.findIndex((v) => v.id === versionId);
  const version = index >= 0 ? versions[index] : undefined;
  if (!version) {
    return (
      <Notice
        tone="warning"
        title="The match changed"
        actions={<Button onClick={onRestart}>Check again</Button>}
      >
        <p>The matching version was removed a moment ago.</p>
      </Notice>
    );
  }
  const publishedOn =
    typeof view.document.publishedOn === 'string' ? view.document.publishedOn : null;

  return (
    <section className="identify-panel" aria-labelledby="match-heading">
      <div className="identify-result-heading">
        <CircleCheck aria-hidden="true" className="identify-icon-success" />
        <h2 id="match-heading">Match found</h2>
      </div>
      <div className="identify-video">
        <Link to={recordPath('video', videoId)} className="identify-video-title">
          {title}
        </Link>
        {publishedOn && <span className="text-meta">{formatCalendarDate(publishedOn)}</span>}
      </div>
      <div className="identify-version">
        <VersionSummary
          version={version}
          fallbackLabel={`Version ${index + 1}`}
          threshold={view.confirmationThreshold}
          confidenceWording="match"
        />
      </div>
      {checked.details && (
        <table className="identify-compare">
          <caption>Compare before confirming</caption>
          <thead>
            <tr>
              <th scope="col">Detail</th>
              <th scope="col">Your file</th>
              <th scope="col">This version</th>
            </tr>
          </thead>
          <tbody>
            <CompareRow
              label="Resolution"
              mine={
                checked.details.width && checked.details.height
                  ? `${checked.details.width}×${checked.details.height}`
                  : null
              }
              theirs={version.width && version.height ? `${version.width}×${version.height}` : null}
            />
            <CompareRow
              label="Duration"
              mine={
                checked.details.durationSeconds
                  ? formatDuration(checked.details.durationSeconds)
                  : null
              }
              theirs={version.durationSeconds ? formatDuration(version.durationSeconds) : null}
            />
            <CompareRow
              label="File size"
              mine={formatFileSize(checked.details.fileSize)}
              theirs={version.fileSize ? formatFileSize(version.fileSize) : null}
            />
          </tbody>
        </table>
      )}
      {version.suppliedByYou ? (
        <Notice tone="info" title="You supplied this match">
          <p>Another member who checks this file can confirm it. Your own match does not count.</p>
        </Notice>
      ) : version.disputedByYou ? (
        <Notice tone="info" title="You reported this match">
          <p>Your file no longer counts toward confidence. You can update your report.</p>
        </Notice>
      ) : version.observedByYou ? (
        <Notice tone="info" title="Your library already found this file">
          <p>The automatic observation counts once. A manual check will replace it.</p>
        </Notice>
      ) : version.confirmedByYou ? (
        <Notice
          tone="success"
          title={confirmedNow ? 'You confirmed this match' : 'You already confirmed this match'}
        >
          <p>Each member counts once.</p>
        </Notice>
      ) : null}
      <div className="identify-actions">
        {!version.suppliedByYou && !version.confirmedByYou && !version.disputedByYou && (
          <Button variant="primary" icon={<CheckCheck />} onClick={() => setConfirming(true)}>
            Confirm match
          </Button>
        )}
        <Button variant="secondary" icon={<Flag />} onClick={() => setReporting(true)}>
          Report incorrect match
        </Button>
        <ButtonLink to={recordPath('video', videoId)} variant="quiet">
          Open the video
        </ButtonLink>
        <Button variant="quiet" onClick={onRestart}>
          Check another file
        </Button>
      </div>
      <ConfirmMatchDialog
        open={confirming}
        videoId={videoId}
        title={title}
        version={version}
        prefill={checked.details}
        onConfirmed={() => setConfirmedNow(true)}
        onClose={() => {
          setConfirming(false);
          void record.refetch();
        }}
      />
      <ReportMatchDialog
        open={reporting}
        videoId={videoId}
        title={title}
        version={version}
        onClose={() => setReporting(false)}
      />
    </section>
  );
}

function CompareRow({
  label,
  mine,
  theirs,
}: {
  label: string;
  mine: string | null;
  theirs: string | null;
}) {
  const differs = mine !== null && theirs !== null && mine !== theirs;
  return (
    <tr>
      <th scope="row">{label}</th>
      <td>{mine ?? <span className="text-meta">Not read</span>}</td>
      <td>
        {theirs ?? <span className="text-meta">Unknown</span>}
        {differs && (
          <Badge tone="warning">
            <TriangleAlert aria-hidden="true" className="inline-icon" />
            Differs
          </Badge>
        )}
      </td>
    </tr>
  );
}

function NoMatchResult({ checked, onRestart }: { checked: Checked; onRestart: () => void }) {
  const member = useSignedInMember();
  const contributor = hasRole(member.role, 'contributor');
  const navigate = useNavigate();
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const [includeDetails, setIncludeDetails] = useState(true);
  const [added, setAdded] = useState<{ video: VideoSummary; outcome: 'added' | 'exists' } | null>(
    null,
  );
  const searching = query !== '';
  const results = useVideoList({ q: query }, searching);

  const version = (): ProposedVersionInput => {
    const details = includeDetails ? checked.details : null;
    const result: ProposedVersionInput = { oshash: checked.oshash };
    if (details?.fileSize) result.fileSize = details.fileSize;
    if (details?.width && details.height) {
      result.width = details.width;
      result.height = details.height;
    }
    if (details?.durationSeconds) result.durationSeconds = details.durationSeconds;
    return result;
  };

  const submit = (event: SubmitEvent) => {
    event.preventDefault();
    if (!looksLikeOshash(text)) setQuery(text.trim());
  };

  if (added) {
    return (
      <Notice
        tone="success"
        title={added.outcome === 'added' ? 'File version added' : 'This file is already known'}
        actions={
          <>
            <ButtonLink to={recordPath('video', added.video.id)} variant="primary">
              Open {added.video.title}
            </ButtonLink>
            <Button variant="secondary" onClick={onRestart}>
              Check another file
            </Button>
          </>
        }
      >
        <p>
          {added.outcome === 'added'
            ? 'The next lookup of this file finds the video. Its metadata did not change.'
            : 'The video already has this file as a version, so nothing was added.'}
        </p>
      </Notice>
    );
  }

  return (
    <section className="identify-panel" aria-labelledby="no-match-heading">
      <div className="identify-result-heading">
        <ScanSearch aria-hidden="true" />
        <h2 id="no-match-heading">No published match</h2>
      </div>
      <p className="text-secondary">
        No video in this share has this file yet.{' '}
        {contributor
          ? 'Find the video by its title and add your file to it, or propose a new video.'
          : 'Find the video by its title.'}
      </p>
      <form role="search" className="list-toolbar" onSubmit={submit} aria-label="Find by title">
        <ListSearchField
          placeholder="Search by title…"
          id="identify-title"
          label="Title"
          value={text}
          onChange={(event) => setText(event.target.value)}
          autoComplete="off"
        />
        <div>
          <Button type="submit" variant="secondary">
            Search
          </Button>
        </div>
      </form>
      {contributor && (
        <p className="text-meta" id="identify-adds-publish">
          Adding your file publishes it as a new version right away.
        </p>
      )}
      {contributor && checked.details && (
        <Checkbox
          label={`Include the details of my file: ${detailsText(checked.details)}`}
          description="Optional. Clear this to send only the OSHash."
          checked={includeDetails}
          onChange={(event) => setIncludeDetails(event.target.checked)}
        />
      )}
      {searching &&
        (results.isPending ? (
          <LoadingState label="Searching" rows={2} />
        ) : results.isError && !results.data ? (
          <Notice tone="danger" title="The catalog could not be searched">
            <p>Try again in a moment.</p>
          </Notice>
        ) : results.data.items.length === 0 ? (
          <EmptyState
            compact
            icon={<Search />}
            title={`No videos match “${query}”`}
            headingLevel={3}
          />
        ) : (
          <div className="list-results">
            <ListCount total={results.data.total} singular="video" />
            <ul className="identify-candidates" aria-label="Videos">
              {results.data.items.map((video) => (
                <Candidate
                  key={video.id}
                  video={video}
                  contributor={contributor}
                  version={version}
                  onAdded={(outcome) => setAdded({ video, outcome })}
                />
              ))}
            </ul>
            <ScrollFooter list={results} count={results.data.items.length} singular="video" />
          </div>
        ))}
      <div className="identify-actions">
        {contributor && (
          <Button
            variant={searching ? 'secondary' : 'primary'}
            icon={<Plus />}
            onClick={() => {
              handOffVersion(version());
              void navigate('/add/video');
            }}
          >
            Propose a new video with this file
          </Button>
        )}
        <Button variant="quiet" onClick={onRestart}>
          Check another file
        </Button>
      </div>
    </section>
  );
}

function Candidate({
  video,
  contributor,
  version,
  onAdded,
}: {
  video: VideoSummary;
  contributor: boolean;
  version: () => ProposedVersionInput;
  onAdded: (outcome: 'added' | 'exists') => void;
}) {
  const add = useAddVersion(video.id);
  const meta = [
    video.studios.map((studio) => studio.name).join(', '),
    video.publishedOn ? formatCalendarDate(video.publishedOn) : '',
    formatCount(video.versionCount, 'version'),
  ]
    .filter(Boolean)
    .join(' · ');
  return (
    <li className="identify-candidate">
      <div>
        <Link to={recordPath('video', video.id)} className="record-link">
          {video.title}
        </Link>
        {meta && <span className="text-meta">{meta}</span>}
        {add.isError && (
          <p className="field-error" role="alert">
            {isApiError(add.error) ? add.error.message : 'The file could not be added. Try again.'}
          </p>
        )}
      </div>
      {contributor && (
        <Button
          size="small"
          variant="secondary"
          loading={add.isPending}
          aria-label={`Add my file to ${video.title}`}
          onClick={() => add.mutate(version(), { onSuccess: (result) => onAdded(result.outcome) })}
        >
          Add my file here
        </Button>
      )}
    </li>
  );
}
