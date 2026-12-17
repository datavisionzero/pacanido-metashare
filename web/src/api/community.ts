import { usePagedList } from './usePagedList';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { withQuery } from './paths';
import { apiRequest } from './client';
import type { MemberRef, Role } from './types';

// Community communication (decision record 0028): member profiles, announcements, private administrative messages,
// the optional onboarding checklist, and per-type notification delivery. The server checks every request; these
// hooks only shape the calls.

const web = '/api/web';

export interface ProfileCounts {
  publishedContributions: number;
  osHashesSubmitted: number;
  matchesConfirmed: number;
}

export interface MemberProfile {
  username: string;
  displayName: string | null;
  role: Role;
  joinedAt: string;
  pictureImageId: string | null;
  bio: string | null;
  counts: ProfileCounts;
  isSelf: boolean;
}

export interface OwnProfile {
  displayName: string | null;
  bio: string | null;
  communityProfiles: boolean;
  /** Moderators hid the profile and the hidden bio is still the stored one. */
  bioRestricted: boolean;
}

export interface Announcement {
  id: string;
  title: string;
  body: string;
  author: MemberRef;
  publishedAt: string;
  updatedAt: string | null;
}

export interface AnnouncementInput {
  title: string;
  body: string;
}

export interface AdminMessage {
  id: string;
  author: MemberRef;
  fromMember: boolean;
  body: string;
  createdAt: string;
}

export interface ConversationSummary {
  id: string;
  member: MemberRef;
  subject: string;
  createdAt: string;
  lastMessageAt: string;
  messages: number;
  lastFromMember: boolean;
}

export interface Conversation {
  id: string;
  member: MemberRef;
  subject: string;
  createdAt: string;
  messages: AdminMessage[];
}

export interface StartConversationInput {
  username: string;
  subject: string;
  body: string;
}

export type OnboardingStepKey = 'profile' | 'security' | 'rules' | 'api_key' | 'contribution';

export interface OnboardingStep {
  key: OnboardingStepKey;
  done: boolean;
  /** The member marks this step done; the others complete from what the member did. */
  manual: boolean;
}

export interface Onboarding {
  dismissed: boolean;
  steps: OnboardingStep[];
}

export type NotificationDelivery = 'in_app' | 'immediate' | 'digest';

export interface NotificationTypeSetting {
  type: string;
  label: string;
  delivery: NotificationDelivery;
  defaultDelivery: NotificationDelivery;
  /** Notices of this type carry a deadline; a daily digest can arrive after it is close. */
  hasDeadline: boolean;
}

export interface NotificationSettings {
  emailAvailable: boolean;
  emailVerified: boolean;
  digestTime: string;
  types: NotificationTypeSetting[];
}

export const communityPaths = {
  profile: (username: string) => `${web}/members/${encodeURIComponent(username)}/profile`,
  ownProfile: `${web}/account/profile`,
  announcements: `${web}/announcements`,
  announcement: (id: string) => `${web}/announcements/${encodeURIComponent(id)}`,
  adminAnnouncements: `${web}/admin/announcements`,
  adminAnnouncement: (id: string) => `${web}/admin/announcements/${encodeURIComponent(id)}`,
  messages: `${web}/messages`,
  message: (id: string) => `${web}/messages/${encodeURIComponent(id)}`,
  adminMessages: `${web}/admin/messages`,
  adminMessage: (id: string) => `${web}/admin/messages/${encodeURIComponent(id)}`,
  onboarding: `${web}/onboarding`,
  notificationSettings: `${web}/account/notification-settings`,
} as const;

export const communityApi = {
  profile: (username: string, signal?: AbortSignal) =>
    apiRequest<MemberProfile>('GET', communityPaths.profile(username), { signal }),
  ownProfile: (signal?: AbortSignal) =>
    apiRequest<OwnProfile>('GET', communityPaths.ownProfile, { signal }),
  updateBio: (bio: string | null) =>
    apiRequest<OwnProfile>('PUT', communityPaths.ownProfile, { body: { bio } }),
  announcements: (signal?: AbortSignal, page?: number) =>
    apiRequest<{ total: number; items: Announcement[] }>(
      'GET',
      withQuery(communityPaths.announcements, { page }),
      { signal },
    ),
  announcement: (id: string, signal?: AbortSignal) =>
    apiRequest<Announcement>('GET', communityPaths.announcement(id), { signal }),
  publishAnnouncement: (body: AnnouncementInput) =>
    apiRequest<Announcement>('POST', communityPaths.adminAnnouncements, { body }),
  updateAnnouncement: (id: string, body: AnnouncementInput) =>
    apiRequest<Announcement>('PUT', communityPaths.adminAnnouncement(id), { body }),
  deleteAnnouncement: (id: string) =>
    apiRequest<unknown>('DELETE', communityPaths.adminAnnouncement(id)),
  conversations: (admin: boolean, username?: string, signal?: AbortSignal, page?: number) =>
    apiRequest<{ total: number; items: ConversationSummary[] }>(
      'GET',
      withQuery(admin ? communityPaths.adminMessages : communityPaths.messages, { username, page }),
      { signal },
    ),
  conversation: (admin: boolean, id: string, signal?: AbortSignal) =>
    apiRequest<Conversation>(
      'GET',
      admin ? communityPaths.adminMessage(id) : communityPaths.message(id),
      { signal },
    ),
  startConversation: (body: StartConversationInput) =>
    apiRequest<Conversation>('POST', communityPaths.adminMessages, { body }),
  reply: (admin: boolean, id: string, body: string) =>
    apiRequest<Conversation>(
      'POST',
      `${admin ? communityPaths.adminMessage(id) : communityPaths.message(id)}/messages`,
      { body: { body } },
    ),
  onboarding: (signal?: AbortSignal) =>
    apiRequest<Onboarding>('GET', communityPaths.onboarding, { signal }),
  dismissOnboarding: () =>
    apiRequest<Onboarding>('POST', `${communityPaths.onboarding}/dismiss`, { body: {} }),
  markOnboardingStep: (step: OnboardingStepKey, done: boolean) =>
    apiRequest<Onboarding>('POST', `${communityPaths.onboarding}/steps/${step}`, {
      body: { done },
    }),
  notificationSettings: (signal?: AbortSignal) =>
    apiRequest<NotificationSettings>('GET', communityPaths.notificationSettings, { signal }),
  updateNotificationSettings: (types: Record<string, NotificationDelivery>) =>
    apiRequest<NotificationSettings>('PUT', communityPaths.notificationSettings, {
      body: { types },
    }),
};

export const communityKeys = {
  profile: (username: string) => ['members', 'profile', username] as const,
  ownProfile: ['account', 'community-profile'] as const,
  announcements: ['announcements'] as const,
  announcement: (id: string) => ['announcements', id] as const,
  conversations: (admin: boolean) => ['messages', admin ? 'admin' : 'own'] as const,
  conversationList: (admin: boolean, username: string) =>
    ['messages', admin ? 'admin' : 'own', 'list', username] as const,
  conversation: (admin: boolean, id: string) =>
    ['messages', admin ? 'admin' : 'own', 'detail', id] as const,
  onboarding: ['onboarding'] as const,
  notificationSettings: ['account', 'notification-settings'] as const,
};

export function useMemberProfile(username: string) {
  return useQuery({
    queryKey: communityKeys.profile(username),
    queryFn: ({ signal }) => communityApi.profile(username, signal),
    enabled: username.length > 0,
    retry: false,
  });
}

export function useOwnProfile() {
  return useQuery({
    queryKey: communityKeys.ownProfile,
    queryFn: ({ signal }) => communityApi.ownProfile(signal),
  });
}

export function useUpdateBio() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (bio: string | null) => communityApi.updateBio(bio),
    onSuccess: (profile) => {
      queryClient.setQueryData(communityKeys.ownProfile, profile);
      void queryClient.invalidateQueries({ queryKey: ['members', 'profile'] });
      void queryClient.invalidateQueries({ queryKey: communityKeys.onboarding });
    },
  });
}

export function useAnnouncements() {
  return usePagedList(communityKeys.announcements, (page, signal) =>
    communityApi.announcements(signal, page),
  );
}

export function useAnnouncement(id: string) {
  return useQuery({
    queryKey: communityKeys.announcement(id),
    queryFn: ({ signal }) => communityApi.announcement(id, signal),
    retry: false,
  });
}

function useAnnouncementMutation<TArgs>(run: (args: TArgs) => Promise<unknown>) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: run,
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: communityKeys.announcements }),
  });
}

export function usePublishAnnouncement() {
  return useAnnouncementMutation((input: AnnouncementInput) =>
    communityApi.publishAnnouncement(input),
  );
}

export function useUpdateAnnouncement() {
  return useAnnouncementMutation(({ id, input }: { id: string; input: AnnouncementInput }) =>
    communityApi.updateAnnouncement(id, input),
  );
}

export function useDeleteAnnouncement() {
  return useAnnouncementMutation((id: string) => communityApi.deleteAnnouncement(id));
}

export function useConversations(admin: boolean, username = '') {
  return usePagedList(communityKeys.conversationList(admin, username), (page, signal) =>
    communityApi.conversations(admin, username || undefined, signal, page),
  );
}

export function useConversation(admin: boolean, id: string) {
  return useQuery({
    queryKey: communityKeys.conversation(admin, id),
    queryFn: ({ signal }) => communityApi.conversation(admin, id, signal),
    retry: false,
  });
}

export function useStartConversation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: StartConversationInput) => communityApi.startConversation(input),
    onSuccess: (conversation) => {
      queryClient.setQueryData(communityKeys.conversation(true, conversation.id), conversation);
      void queryClient.invalidateQueries({ queryKey: communityKeys.conversations(true) });
    },
  });
}

export function useReply(admin: boolean, id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: string) => communityApi.reply(admin, id, body),
    onSuccess: (conversation) => {
      queryClient.setQueryData(communityKeys.conversation(admin, id), conversation);
      void queryClient.invalidateQueries({ queryKey: communityKeys.conversations(admin) });
    },
  });
}

export function useOnboarding(enabled = true) {
  return useQuery({
    queryKey: communityKeys.onboarding,
    queryFn: ({ signal }) => communityApi.onboarding(signal),
    enabled,
  });
}

export function useDismissOnboarding() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => communityApi.dismissOnboarding(),
    onSuccess: (view) => queryClient.setQueryData(communityKeys.onboarding, view),
  });
}

export function useMarkOnboardingStep() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ step, done }: { step: OnboardingStepKey; done: boolean }) =>
      communityApi.markOnboardingStep(step, done),
    onSuccess: (view) => queryClient.setQueryData(communityKeys.onboarding, view),
  });
}

export function useNotificationSettings() {
  return useQuery({
    queryKey: communityKeys.notificationSettings,
    queryFn: ({ signal }) => communityApi.notificationSettings(signal),
  });
}

export function useUpdateNotificationSettings() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (types: Record<string, NotificationDelivery>) =>
      communityApi.updateNotificationSettings(types),
    onSuccess: (settings) => queryClient.setQueryData(communityKeys.notificationSettings, settings),
  });
}
