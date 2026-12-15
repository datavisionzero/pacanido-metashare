import type { SubmissionComment } from '../../api';

export interface ThreadEntry {
  comment: SubmissionComment;
  replies: SubmissionComment[];
}

/** Groups replies under the comment that started their thread, in the order they were written. */
export function threadEntries(comments: readonly SubmissionComment[]): ThreadEntry[] {
  const byId = new Map(comments.map((comment) => [comment.id, comment]));
  const rootOf = (comment: SubmissionComment): string => {
    let current = comment;
    const seen = new Set<string>();
    while (current.parentId && byId.has(current.parentId) && !seen.has(current.id)) {
      seen.add(current.id);
      current = byId.get(current.parentId) as SubmissionComment;
    }
    return current.id;
  };
  const entries = new Map<string, ThreadEntry>();
  for (const comment of comments) {
    const root = rootOf(comment);
    if (root === comment.id) entries.set(comment.id, { comment, replies: [] });
  }
  for (const comment of comments) {
    const root = rootOf(comment);
    if (root !== comment.id) entries.get(root)?.replies.push(comment);
  }
  return [...entries.values()];
}
