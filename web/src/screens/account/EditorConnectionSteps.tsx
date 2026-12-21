/** Keep the consent step visible wherever members connect a folder. */
export function EditorConnectionSteps() {
  return (
    <ol className="steps">
      <li>
        To submit and follow work as a Contributor or higher, create a separate key with{' '}
        <strong>Read, Contribute and Manage submissions</strong>. Add <strong>Confirm</strong> to
        report incorrect matches.
      </li>
      <li>
        Open <strong>Connect Share…</strong> in an Editor build that supports Contribution API draft
        4. Paste the base URL into <strong>API root</strong> and the secret into{' '}
        <strong>Member key</strong>. Choose <strong>Verify and Connect</strong>.
      </li>
      <li>
        Use <strong>Add Folder…</strong> to select a folder. The Editor sends OSHashes for lookup,
        including unmatched ones, even if the server matches locally. If you agree, select the
        account under <strong>Share</strong> and choose <strong>Assign Share</strong>.
      </li>
    </ol>
  );
}
