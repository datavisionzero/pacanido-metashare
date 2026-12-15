// Short walkthroughs linked from Help (Vision: "Help where it is needed"). M5 adds identifying a file, contributing a
// correction, and responding to feedback; the Help page shows the section once this list has entries.

export interface TaskGuide {
  to: string;
  title: string;
  summary: string;
}

export const TASK_GUIDES: readonly TaskGuide[] = [
  {
    to: '/help/connect-pacanido',
    title: 'Connect pacanido',
    summary: 'Use this share as a metadata source for your library.',
  },
];
