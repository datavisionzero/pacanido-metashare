import { createContext, useContext } from 'react';

/**
 * Where a credited member's name links to, or null when there is no page to open. The signed-in shell links names to
 * profile pages while community profiles are on; elsewhere names stay plain text.
 */
export type MemberLinkResolver = (username: string) => string | null;

export const MemberLinkContext = createContext<MemberLinkResolver>(() => null);

export function useMemberLink(username: string): string | null {
  return useContext(MemberLinkContext)(username);
}

/** The path of a member's profile page. */
export function memberProfilePath(username: string): string {
  return `/members/${encodeURIComponent(username)}`;
}
