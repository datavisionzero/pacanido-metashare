import { PageTitle } from '../../app/shell/PageTitle';
import { Link } from 'react-router';
import { ArrowLeft } from 'lucide-react';
import { useApiKeys } from '../../api';
import { API_ACCESS_PATH } from '../../app/navigation';
import { useDocumentTitle } from '../../app/useSession';
import { CopyField, LoadingState, ServiceFailureState } from '../../components';
import { ConnectionProfile } from '../account/ConnectionProfile';
import { EditorConnectionSteps } from '../account/EditorConnectionSteps';
import { INTEGRATION_GUIDE } from '../account/apiDocs';
import './Help.css';

/** Help → Connect pacanido: the walkthrough the vision places in Help, linked from API access. */
export function ConnectPacanidoGuide() {
  useDocumentTitle('Connect pacanido');
  const keys = useApiKeys();

  return (
    <div className="page page-narrow help-guide">
      <Link to="/help" className="quiet-link help-back">
        <ArrowLeft aria-hidden="true" /> Help &amp; community rules
      </Link>
      <PageTitle help="Server and Editor connect to this share independently. File names, paths and videos stay on your devices.">
        Connect pacanido
      </PageTitle>

      <p>
        Connect either application directly to this share. Create a separate key for each in{' '}
        <Link to={API_ACCESS_PATH}>API access</Link>. Copy the secret while it’s visible. You’ll see
        it only once.
      </p>

      {keys.isPending ? (
        <LoadingState label="Loading the connection details" rows={3} />
      ) : keys.isError && !keys.data ? (
        <ServiceFailureState
          compact
          error={keys.error}
          onRetry={() => void keys.refetch()}
          retrying={keys.isFetching}
        />
      ) : (
        <ConnectionSteps url={keys.data.apiBaseUrl} index={keys.data.hashIndexAvailable} />
      )}
    </div>
  );
}

function ConnectionSteps({ url, index }: { url: string; index: boolean }) {
  return (
    <>
      <CopyField label="API base URL" value={url} />
      <nav className="row" aria-label="Connection guide">
        <a href="#guide-key-heading">Server</a>
        <a href="#guide-editor-heading">Editor</a>
        <a href="#guide-publish-heading">Contribute</a>
        <a href="#guide-trouble-heading">Troubleshooting</a>
      </nav>

      <section className="section" aria-labelledby="guide-key-heading">
        <h2 id="guide-key-heading">1. Create a server key with Read</h2>
        <p>
          Name the key after your library and select <strong>Read</strong> to identify files. Add{' '}
          <strong>Confirm</strong> only for optional match observations.
        </p>
      </section>

      <section className="section" aria-labelledby="guide-source-heading">
        <h2 id="guide-source-heading">2. Add the share in pacanido Server</h2>
        <ol className="steps">
          <li>
            Open <strong>Metadata sources → Add source → Connect an API source</strong>.
          </li>
          <li>
            Paste the base URL into <strong>API endpoint</strong> and the server key’s secret into{' '}
            <strong>API key</strong>.
          </li>
          {index ? (
            <li>
              Leave the library selection empty and choose <strong>Connect source</strong>. You’ll
              select the library when you bind it. This keeps unmatched hashes on your server.
            </li>
          ) : (
            <li>
              Select the libraries and choose <strong>Remote lookup</strong>. This sends OSHashes to
              the share, including the hashes of files it may not recognize. If you agree, choose{' '}
              <strong>Connect source</strong>.
            </li>
          )}
        </ol>
      </section>

      <section className="section" aria-labelledby="guide-profile-heading">
        {index ? (
          <>
            <h2 id="guide-profile-heading">3. Bind the library</h2>
            <ol className="steps">
              <li>
                In a server build that supports Contribution API draft 4, open{' '}
                <strong>Libraries → your library → Settings → Metashare</strong>.
              </li>
              <li>
                Select the <strong>Server connection</strong> and choose{' '}
                <strong>Preview binding</strong>. Check the share, member, profile and affected
                libraries. Look for <strong>Local hash index</strong>.
              </li>
              <li>
                Published descriptions will replace existing metadata. Choose{' '}
                <strong>Confirm binding</strong> to install the profile and follow published
                changes. Make corrections on the share or in the Editor.
              </li>
            </ol>
            <p className="text-secondary">
              Server 0.5.0 can use the local hash index on its own. Update the server before binding
              a library or enabling observations on this share.
            </p>
          </>
        ) : (
          <>
            <h2 id="guide-profile-heading">3. Check the profile</h2>
            <p className="text-secondary">
              A profile defines a library’s custom fields. For a standalone source, install the
              share’s current custom profile under <strong>System → Profiles</strong> and select it
              for your library.
            </p>
          </>
        )}
        <ConnectionProfile />
      </section>

      <section className="section" aria-labelledby="guide-sync-heading">
        {index ? (
          <>
            <h2 id="guide-sync-heading">4. Sync the hash index</h2>
            <p className="text-secondary">
              Leave pacanido running. It compares files locally on the first sync and checks for
              changes every 15 minutes by default. A file keeps its placeholder until it matches.
              Probable matches appear right away with a marker that clears when they become exact.
            </p>
            <p className="text-secondary">
              Anyone with Read can download the published OSHashes. The share sees requests for
              matched videos. Each page of up to 100 indexed videos and each batch of up to 50
              matches costs one request. All your keys share one daily allowance.
            </p>
            <p className="text-secondary">
              A separate library check follows corrections to known records, even if the hashes stay
              the same. See <strong>Last check</strong> and <strong>Next library check</strong> in
              the library’s Metashare settings.
            </p>
            <p className="text-secondary">
              To switch from Remote lookup, choose <strong>Verify and refresh</strong> on the
              source. Under <strong>Libraries</strong>, set <strong>Matching</strong> to{' '}
              <strong>Local hash index</strong>. In <strong>Local reference catalog</strong>, select{' '}
              <strong>Hash index</strong>, choose <strong>Every 15 minutes</strong> and{' '}
              <strong>Save and sync now</strong>.
            </p>
          </>
        ) : (
          <>
            <h2 id="guide-sync-heading">4. Check unmatched files</h2>
            <p className="text-secondary">
              Remote lookup sends each file’s OSHash to the share. If a version is published later,
              choose <strong>Overview → Check unmatched files again</strong> on the source. To keep
              unmatched hashes on your server, wait for the local hash index to become available.
            </p>
          </>
        )}
      </section>

      <section className="section" aria-labelledby="guide-editor-heading">
        <h2 id="guide-editor-heading">Connect pacanido Editor</h2>
        <EditorConnectionSteps />
        <p className="text-secondary">
          The Editor stores the key in Keychain. Choose <strong>None</strong> to stop lookups for
          the folder. The same file can have different paths on the Mac and the server. Files
          smaller than 128 KiB have no OSHash.
        </p>
      </section>

      <section className="section" aria-labelledby="guide-publish-heading">
        <h2 id="guide-publish-heading">Contribute a video</h2>
        <ol className="steps">
          <li>
            Under <strong>Unmatched</strong>, select a file. Choose <strong>Contribute…</strong> and
            remove private text from the suggested title before <strong>Search</strong>.
          </li>
          <li>
            If the video exists, choose <strong>Add Version…</strong> and check the video, OSHash
            and technical details. <strong>Publish Now</strong> adds an available version
            immediately.
          </li>
          <li>
            For a new video, choose <strong>Propose New Video…</strong> and{' '}
            <strong>Validate and Review</strong>. Check the proposed data, then choose{' '}
            <strong>Publish Now</strong> or <strong>Submit for Review</strong>.
          </li>
        </ol>
        <p className="text-secondary">
          On your own share the first Administrator can publish ordinary proposals immediately with
          direct publication enabled. On a community share, manual review has no deadline. Follow
          the submission in <strong>Catalog &amp; Queue… → Feedback &amp; Drafts</strong>. The video
          and its proposed versions become available together on approval.
        </p>
        <p className="text-secondary">
          After publication, choose <strong>Rescan</strong> in the Editor.{' '}
          {index
            ? 'The next successful index update can match the file with the Editor closed.'
            : 'Recheck unmatched files on the server to pick up the new version.'}
        </p>
      </section>

      <section className="section" aria-labelledby="guide-observations-heading">
        <h2 id="guide-observations-heading">Optional automatic match observations</h2>
        <p>
          With Read and Confirm on the server key, choose <strong>Enable observations…</strong>{' '}
          under <strong>Metashare match observations</strong> for each library and source you want
          to use. You can turn it off at any time. The server sends the OSHash and the share’s video
          and version IDs for matches, including probable ones. File names and paths stay local.
        </p>
        <p>
          Each member counts once toward confidence. An observation means the file exists. You can
          still check it yourself. If the match is wrong, open the version’s menu on this share,
          choose <strong>Report incorrect match</strong> and explain why. Further scans cannot
          restore your withdrawn observation.
        </p>
      </section>

      <section className="section" aria-labelledby="guide-trouble-heading">
        <h2 id="guide-trouble-heading">If the connection fails</h2>
        <p>
          During a temporary outage, the server keeps its last metadata and retries. Local playback
          continues. If the share, account or profile ID changed, check the connection and preview
          the binding again.
        </p>
        <p>
          The Editor’s local file tools still work. Wait for a successful lookup before treating a
          file as unmatched. In <strong>Catalog &amp; Queue… → Queue</strong> choose{' '}
          <strong>Send Approved Request</strong> for unsent work. If delivery is uncertain, check
          the share first. <strong>Retry Original Request</strong> reuses the saved operation ID for
          up to 23 hours after the first attempt.
        </p>
        <table className="table">
          <caption className="visually-hidden">What pacanido’s error means</caption>
          <thead>
            <tr>
              <th scope="col">pacanido reports</th>
              <th scope="col">What to do</th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <th scope="row">401</th>
              <td>The key is mistyped, expired, or revoked. Create a new key.</td>
            </tr>
            <tr>
              <th scope="row">403</th>
              <td>
                Check the key’s permissions for this action in{' '}
                <Link to={API_ACCESS_PATH}>API access</Link>. Your account may be restricted or API
                access may be off for your role.
              </td>
            </tr>
            {index && (
              <tr>
                <th scope="row">410</th>
                <td>The saved sync position expired. The library needs a fresh snapshot.</td>
              </tr>
            )}
            <tr>
              <th scope="row">429</th>
              <td>
                Today’s requests are used up. They reset at midnight UTC, and pacanido waits until
                then. If your limit was raised sooner, refresh the source in pacanido.
              </td>
            </tr>
            <tr>
              <th scope="row">503</th>
              <td>The share is temporarily unavailable. The server will retry.</td>
            </tr>
          </tbody>
        </table>
        <p className="text-meta">
          For installation steps, compatible builds and API examples, read the{' '}
          <a href={INTEGRATION_GUIDE.href} target="_blank" rel="noreferrer">
            integration guide
          </a>
          .
        </p>
      </section>
    </>
  );
}
