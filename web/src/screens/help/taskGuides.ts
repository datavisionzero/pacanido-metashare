// Short walkthroughs linked from Help (Vision: "Help where it is needed"): identifying a file, contributing a
// correction, responding to feedback, and connecting pacanido.

export interface TaskGuide {
  to: string;
  title: string;
  summary: string;
}

export const IDENTIFY_GUIDE_PATH = '/help/identify-a-file';
export const CORRECTION_GUIDE_PATH = '/help/contribute-a-correction';
export const FEEDBACK_GUIDE_PATH = '/help/respond-to-feedback';

export const TASK_GUIDES: readonly TaskGuide[] = [
  {
    to: IDENTIFY_GUIDE_PATH,
    title: 'Identify a file',
    summary: 'Find the video a file on your device belongs to, and confirm or report the match.',
  },
  {
    to: CORRECTION_GUIDE_PATH,
    title: 'Contribute a correction',
    summary: 'Edit a record, check the preview, and submit it for review.',
  },
  {
    to: FEEDBACK_GUIDE_PATH,
    title: 'Respond to feedback',
    summary: 'Revise a submission when a reviewer requests changes.',
  },
  {
    to: '/help/connect-pacanido',
    title: 'Connect pacanido',
    summary: 'Connect Server and Editor, identify files and contribute a video.',
  },
];

/** Terms members meet in the catalog and the contribution workflow, in alphabetical order. */
export const GLOSSARY: readonly { term: string; definition: string }[] = [
  {
    term: 'Archived',
    definition:
      'A record taken out of the active catalog. Searches and lookups no longer return it, and a contribution can propose to reactivate it.',
  },
  {
    term: 'Confirmation',
    definition:
      'A manual check that a file matches a version. Automatic observations count toward the same total and show file presence only. Each member counts once, excluding the supplier.',
  },
  {
    term: 'Correction deadline',
    definition:
      'The time you have to send a revision after a reviewer requests changes. Without a revision the submission closes and nothing is published.',
  },
  {
    term: 'Draft',
    definition:
      'Your private, unfinished change. Only you can see it, and nothing in it is published until you submit it and it is approved, or until you publish it directly where your role allows that.',
  },
  {
    term: 'Match',
    definition: 'The link between an OSHash and one version of a video.',
  },
  {
    term: 'Metadata profile',
    definition:
      'The custom fields this share uses in addition to the standard ones. A library that imports them needs the same profile.',
  },
  {
    term: 'OSHash',
    definition:
      'A fingerprint calculated from a video file’s size and parts of its content. It finds the video a file belongs to. The file itself never leaves your device.',
  },
  {
    term: 'Record',
    definition: 'One video, person, studio, or classification in the catalog.',
  },
  {
    term: 'Submission',
    definition:
      'A change sent for review. It is approved, rejected, or returned with a request for changes. You follow it under My contributions.',
  },
  {
    term: 'Version',
    definition:
      'One file of a video. Two files of different resolutions belong to the same video as separate versions. A video can also have no version yet.',
  },
];
