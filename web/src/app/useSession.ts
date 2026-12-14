import { createContext, useContext, useEffect } from 'react';
import { useBootstrap, type Bootstrap, type Member, type ShareInfo } from '../api';

/** The bootstrap data. Only call below <Boot>, which renders children once it has loaded. */
export function useBootstrapData(): Bootstrap {
  const { data } = useBootstrap();
  if (!data) throw new Error('Bootstrap data is not loaded yet.');
  return data;
}

export function useShare(): ShareInfo {
  return useBootstrapData().share;
}

/** The signed-in member, or null when signed out. */
export function useMember(): Member | null {
  return useBootstrapData().session?.member ?? null;
}

/**
 * The member of the session that <Boot> rendered the signed-in shell for. Reading it from context
 * instead of the query cache keeps the shell consistent while a sign-out or an expired session is
 * still on its way to <Boot>, for example when a navigation renders the shell in between.
 */
export const SignedInMemberContext = createContext<Member | null>(null);

/** The signed-in member. Only call inside the signed-in shell. */
export function useSignedInMember(): Member {
  const member = useContext(SignedInMemberContext);
  if (!member) throw new Error('No member is signed in.');
  return member;
}

/** The share's name, with a neutral fallback before setup names it. */
export function shareDisplayName(share: Pick<ShareInfo, 'name'> | undefined): string {
  const name = share?.name?.trim();
  return name ? name : 'Metashare';
}

/** Sets the browser tab title to "<page> · <share name>". */
export function useDocumentTitle(page?: string): void {
  const { data } = useBootstrap();
  const shareName = shareDisplayName(data?.share);
  useEffect(() => {
    document.title = page ? `${page} · ${shareName}` : shareName;
  }, [page, shareName]);
}

export function memberName(member: Pick<Member, 'displayName' | 'username'>): string {
  const display = member.displayName?.trim();
  return display ? display : member.username;
}
