/**
 * Whether the page offers an emailed reset link. The server says so with `emailRecoveryAvailable`; a server without
 * the field offers it whenever the share's email policy allows addresses.
 */
export function emailRecoveryOffered(share: {
  emailPolicy: string;
  emailRecoveryAvailable?: boolean;
}): boolean {
  if (typeof share.emailRecoveryAvailable === 'boolean') return share.emailRecoveryAvailable;
  return share.emailPolicy !== 'disabled';
}
