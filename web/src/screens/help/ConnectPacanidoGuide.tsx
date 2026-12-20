import { PageTitle } from '../../app/shell/PageTitle';
import { Link } from 'react-router';
import { ArrowLeft } from 'lucide-react';
import { useApiKeys } from '../../api';
import { API_ACCESS_PATH } from '../../app/navigation';
import { useDocumentTitle } from '../../app/useSession';
import { CopyField, LoadingState, ServiceFailureState } from '../../components';
import { ConnectionProfile } from '../account/ConnectionProfile';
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
      <PageTitle help="Use this share as a metadata source for a pacanido library. File names, paths and videos stay on your server.">
        Connect pacanido
      </PageTitle>

      <section className="section" aria-labelledby="guide-key-heading">
        <h2 id="guide-key-heading">1. Create a key with Read</h2>
        <p>
          On <Link to={API_ACCESS_PATH}>API access</Link>, create a key named after the library and
          select <strong>Read</strong> to identify files. Add <strong>Confirm</strong> only for
          optional match observations. Copy the secret now. Never reuse your editor key.
        </p>
      </section>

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
      <section className="section" aria-labelledby="guide-source-heading">
        <h2 id="guide-source-heading">2. Add the share in pacanido</h2>
        <CopyField label="Server URL" value={url} />
        <ol className="steps">
          <li>
            Open <strong>Metadata sources → Add source → Connect an API source</strong>.
          </li>
          <li>Paste the server URL above and the key’s secret.</li>
          {index ? (
            <li>
              Leave the library selection empty and choose <strong>Connect source</strong>. You’ll
              select the library when you bind it. This keeps unmatched hashes on your server.
            </li>
          ) : (
            <li>
              Select the libraries and choose <strong>Remote lookup</strong>. This sends OSHashes to
              the share, including the hashes of files it may not recognize.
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
                In pacanido Server 0.5.0, open{' '}
                <strong>Libraries → your library → Settings → Metashare</strong>.
              </li>
              <li>
                Select the connection and choose <strong>Preview binding</strong>. Check the share,
                member, profile and affected libraries. Look for <strong>Local hash index</strong>.
              </li>
              <li>
                Choose <strong>Confirm binding</strong>. The server installs the share’s profile and
                follows published changes. Published records replace local metadata.
              </li>
            </ol>
          </>
        ) : (
          <>
            <h2 id="guide-profile-heading">3. Check the profile</h2>
            <p className="text-secondary">
              A profile defines a library’s custom fields. For a custom profile, install the same
              profile file in pacanido. A newer revision from the share installs directly.
            </p>
          </>
        )}
        <ConnectionProfile />
      </section>

      <section className="section" aria-labelledby="guide-recheck-heading">
        {index ? (
          <>
            <h2 id="guide-recheck-heading">4. Sync the hash index</h2>
            <p className="text-secondary">
              Leave pacanido running. It compares files locally on the first sync and checks for
              changes every 15 minutes by default. A file keeps its placeholder until it matches.
              Probable matches appear right away with a marker that clears when they become exact.
            </p>
            <p className="text-secondary">
              The share sees requests for matched videos. Each page of up to 100 indexed videos and
              each batch of up to 50 matches costs one request. All your keys share one daily
              allowance.
            </p>
            <p className="text-secondary">
              Already using Remote lookup? Choose <strong>Verify and refresh</strong> on the source,
              select <strong>Local hash index</strong> for your library and schedule the{' '}
              <strong>Hash index</strong> collection.
            </p>
          </>
        ) : (
          <>
            <h2 id="guide-recheck-heading">4. Recheck weekly</h2>
            <p className="text-secondary">
              pacanido’s recheck asks again about files that have no match yet. A video often
              appears here before anyone adds its file version. With a weekly recheck your library
              finds such a match within a week.
            </p>
          </>
        )}
      </section>

      <section className="section" aria-labelledby="guide-observations-heading">
        <h2 id="guide-observations-heading">Optional automatic match observations</h2>
        <p>
          On supported servers, enable this separately for each library and source in pacanido. You
          can turn it off at any time. Even with the editor closed, the server can send the OSHash
          and the share’s video and version IDs for a file it finds, including probable matches. No
          file details are included.
        </p>
        <p>
          Each member counts once toward confidence. An observation means the file exists. You can
          still check it yourself. If it is wrong, choose <strong>Report incorrect match</strong>
          and explain why. Future scans will respect your report.
        </p>
      </section>

      {!index && (
        <section className="section" aria-labelledby="guide-limits-heading">
          <h2 id="guide-limits-heading">Earlier clients using Remote lookup</h2>
          <p>These limits apply to pacanido 0.1.0-rc.29.</p>
          <ul className="steps">
            <li>
              It does not refresh videos it already imported. To get corrections, look the video up
              again in pacanido.
            </li>
            <li>
              <strong>Lock a video you edited locally before you look it up again.</strong> Without
              the lock, the new lookup overwrites your edits.
            </li>
            <li>
              If the share moved a file to another video, a new lookup replaces your local video
              with that video.
            </li>
            <li>It does not recognize merged people. The old person stays in your library.</li>
            <li>
              Its live search fails for a studio with an owner or a category with a parent. Lookups
              import them correctly.
            </li>
            <li>
              Large lookups can stop after three attempts. Run Recheck until every file is applied.
              Failed files are never marked unknown.
            </li>
          </ul>
        </section>
      )}

      <section className="section" aria-labelledby="guide-trouble-heading">
        <h2 id="guide-trouble-heading">If the connection fails</h2>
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
                The key lacks Read, your account is restricted, or API access is off for your role.
                Check <Link to={API_ACCESS_PATH}>API access</Link>.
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
              <td>The share is briefly unavailable. pacanido tries again later.</td>
            </tr>
          </tbody>
        </table>
        <p className="text-meta">
          Building your own client? Read the{' '}
          <a href={INTEGRATION_GUIDE.href} target="_blank" rel="noreferrer">
            integration guide
          </a>
          .
        </p>
      </section>
    </>
  );
}
