import type { ConfirmMatchRequest, FileVersion } from '../../api';

/** The typed technical details of a confirmation, as text from the form. */
export interface DetailValues {
  fileSize: string;
  width: string;
  height: string;
  durationSeconds: string;
}

/** The technical details this version does not have yet. Only these can be filled by a confirmation. */
export function missingDetails(version: FileVersion): {
  fileSize: boolean;
  resolution: boolean;
  durationSeconds: boolean;
} {
  return {
    fileSize: version.fileSize == null,
    resolution: version.width == null && version.height == null,
    durationSeconds: version.durationSeconds == null,
  };
}

/**
 * Builds the confirmation request. Without consent no detail is sent, even when fields were typed. With consent only
 * the details the version is missing are sent, and width and height only together.
 */
export function confirmationBody(
  version: FileVersion,
  consent: boolean,
  values: DetailValues,
): ConfirmMatchRequest {
  if (!consent) return {};
  const missing = missingDetails(version);
  const body: ConfirmMatchRequest = {};
  const number = (raw: string) => (raw.trim() === '' ? undefined : Number(raw.trim()));
  const fileSize = number(values.fileSize);
  if (missing.fileSize && fileSize !== undefined) body.fileSize = fileSize;
  const width = number(values.width);
  const height = number(values.height);
  if (missing.resolution && width !== undefined && height !== undefined) {
    body.width = width;
    body.height = height;
  }
  const duration = number(values.durationSeconds);
  if (missing.durationSeconds && duration !== undefined) body.durationSeconds = duration;
  return Object.keys(body).length > 0 ? { shareTechnicalDetails: true, ...body } : {};
}
