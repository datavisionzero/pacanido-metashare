import type { FieldError, RecordType } from './types';

// The active metadata profile, the Administrators' profile editor, the share requirements, and the review state
// after a restore (decision records 0015 and 0018).

/** One code of a code table. */
export interface ProfileCode {
  value: number;
  meaning: string;
  deprecated: boolean;
}

/** A field kind as the server names it in forms and slot lists. */
export type ProfileFieldKind =
  | 'name'
  | 'text'
  | 'date'
  | 'url'
  | 'name_list'
  | 'reference'
  | 'reference_list'
  | 'credits'
  | 'custom_integer'
  | 'custom_string'
  | 'custom_boolean'
  | 'code'
  | 'external_id';

/** One field of a contribution form under a profile. */
export interface FormFieldView {
  field: string;
  kind: ProfileFieldKind;
  label?: string | null;
  /** Required by the schema or by the share's additional requirements. */
  required: boolean;
  /** The source system of an external ID slot. */
  system?: string | null;
  /** The code table of a coded field or a coded custom integer, in value order. */
  codes?: ProfileCode[] | null;
}

export interface FormView {
  recordType: RecordType;
  fields: FormFieldView[];
  /** The labels of the pacanido credit roles, keyed `Actor` and `Director`. Videos only. */
  creditRoles?: Record<string, string> | null;
}

/** The share requirements: required field names per record type. */
export type CatalogRequirementSet = Partial<Record<RecordType, string[]>>;

/** A profile definition in the pacanido file format. */
export interface ProfileDefinitionJson {
  labels?: Record<string, string>;
  externalIds?: Record<string, string>;
  codes?: Record<string, Record<string, { meaning: string; deprecated?: boolean }>>;
}

export interface ActiveProfile {
  id: string;
  name: string;
  description?: string | null;
  /** Null for the built-in Standard profile. */
  publisherRevision?: number | null;
  builtIn: boolean;
  definition: ProfileDefinitionJson;
  updatedAt?: string | null;
  requirements: CatalogRequirementSet;
  forms: FormView[];
}

/** One configurable entry of the editor: a standard field, a profile slot, or a credit role. */
export interface ProfileSlot {
  /** The profile key, for example `people.customString1` or `credits.Actor`. */
  key: string;
  recordType: RecordType;
  field: string;
  kind: ProfileFieldKind | 'credit_role';
}

export type ProfileDraftMode = 'edit' | 'customize' | 'standard';

/** The Administrators' working copy. */
export interface ProfileDraft {
  version: number;
  profileId: string;
  mode: ProfileDraftMode;
  baseProfileId: string;
  basePublisherRevision?: number | null;
  name: string;
  description?: string | null;
  definition: ProfileDefinitionJson;
  /** What blocks publication of the draft itself, by path such as `definition.labels.videos.title`. */
  errors: FieldError[];
  /** The Standard mode: nothing can be edited, only previewed and published. */
  readOnly: boolean;
  updatedAt: string;
  updatedBy?: string | null;
}

export interface SaveProfileDraftRequest {
  version: number;
  name?: string;
  description?: string;
  definition?: ProfileDefinitionJson;
}

export interface ProfileIdentity {
  id: string;
  publisherRevision?: number | null;
  builtIn: boolean;
}

export interface ProfileChange {
  section: 'labels' | 'externalIds' | 'codes';
  key: string;
  kind: 'added' | 'changed' | 'removed' | 'deprecated' | 'reactivated';
  before?: string | null;
  after?: string | null;
}

export interface DependentSet {
  count: number;
  /** Up to 50 record or submission IDs. */
  ids: string[];
}

export interface RequirementImpact {
  recordType: RecordType;
  field: string;
  code: string;
  message: string;
}

export interface ProfileNotice {
  code: string;
  message: string;
}

export interface ProfilePreview {
  /** Present only when nothing blocks publication. */
  previewToken?: string | null;
  draftVersion: number;
  current: ProfileIdentity;
  next: ProfileIdentity;
  switchesProfile: boolean;
  definitionChanged: boolean;
  changes: ProfileChange[];
  errors: FieldError[];
  warnings: ProfileNotice[];
  impact: {
    publishedRecords: DependentSet;
    archivedRecords: DependentSet;
    openProposals: DependentSet;
    requirements: RequirementImpact[];
  };
  requirements: CatalogRequirementSet;
  forms: FormView[];
}

export interface ProfilePublishResult {
  id: string;
  publisherRevision?: number | null;
  definitionChanged: boolean;
  switchedProfile: boolean;
}

export interface RequirementOption {
  field: string;
  /** The server's field kind in lower case, for example `referencelist` or `externalid`. */
  kind: string;
  label?: string | null;
  required: boolean;
  available: boolean;
  /** Why the field cannot be required, when it is not available. */
  unavailable?: string | null;
}

export interface CatalogRequirementsView {
  requirements: CatalogRequirementSet;
  types: { recordType: RecordType; fields: RequirementOption[] }[];
}

export interface RequirementsPreview {
  current: CatalogRequirementSet;
  next: CatalogRequirementSet;
  errors: FieldError[];
  /** Published records that would not meet the added requirements, by record type. */
  incompletePublished: Partial<Record<RecordType, DependentSet>>;
  /** Open submissions that newly fail a requirement and go to manual review on save (up to 50 listed). */
  openProposals?: AffectedProposals | null;
}

export interface AffectedProposals {
  count: number;
  items: { submissionId: string; title: string }[];
}

/** Whether the share is in the review state after a restore. */
export interface RestoreReview {
  underReview: boolean;
  since?: string | null;
  lastRestoredAt?: string | null;
  backupCreatedAt?: string | null;
  /** The number of active API keys the most recent restore kept: 0 when it revoked them, absent without a restore. */
  apiKeysKept?: number | null;
}
