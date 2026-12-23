export type DocumentCategory = 'Unknown' | ConfirmedDocumentCategory;
export type ConfirmedDocumentCategory = 'IdCard' | 'Document' | 'Form' | 'Invoice';
export type DocumentStatus = 'Pending' | 'Processing' | 'Ready' | 'Failed';
export type LanguageHint = 'auto' | 'eng' | 'srp_latn' | 'srp' | 'multilingual';

export interface UserDto {
  id: string;
  username: string;
  email: string;
  firstName: string;
  lastName: string;
  /** Missing in sessions stored before the field existed. */
  isDemo?: boolean;
}

export interface AuthResponse {
  accessToken: string;
  refreshToken: string;
  expiresAtUtc: string;
  user: UserDto;
}

/** Where a file that was uploaded again already is. */
export interface DuplicateDocumentDto {
  documentId: string;
  fileName: string;
  folderId: string;
  folderName: string;
}

export type DocumentExportFormat = 'pdf' | 'txt' | 'md' | 'json' | 'xlsx';

export interface LoginRequest {
  usernameOrEmail: string;
  password: string;
}

export interface RegisterRequest {
  username: string;
  email: string;
  firstName: string;
  lastName: string;
  password: string;
}

export interface FolderDto {
  id: string;
  name: string;
  slug: string;
  documentCount: number;
  createdByUsername: string;
  createdAtUtc: string;
  isOwner: boolean;
  members: FolderMemberDto[];
  customFields: CustomFieldDto[];
}

export type CustomFieldType = 'Text' | 'Number' | 'Date';

/** A value the owner wants read from every document in the folder, and what it is called on paper. */
export interface CustomFieldDto {
  id: string;
  name: string;
  labels: string[];
  type: CustomFieldType;
}

export interface CustomFieldValueDto {
  id: string;
  name: string;
  type: CustomFieldType;
  value: string | null;
  isCorrected: boolean;
}

export interface FolderMemberDto {
  userId: string;
  username: string;
}

export interface BoundingBoxDto {
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

export interface ExplainabilityDto {
  topTokens: string[];
  signals: string[];
}

export interface OcrLineItemDto {
  id: string;
  pageNumber: number;
  lineIndex: number;
  text: string;
  /** What the OCR engine read, before any correction. */
  originalText: string;
  isReviewed: boolean;
  confidence: number;
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

/** Rows of cells; a cell lists the index of every line of the page that is in it. */
export interface DocumentTableDto {
  box: BoundingBoxDto;
  rows: number[][][];
}

export interface DocumentPageDto {
  pageNumber: number;
  width: number;
  height: number;
  imageUrl: string;
  faceBoxes: BoundingBoxDto[];
  tables: DocumentTableDto[];
  lines: OcrLineItemDto[];
}

export type CodeKind = 'payment' | 'fiscal_receipt' | 'link' | 'text';

export interface DocumentCodeDto {
  pageNumber: number;
  format: string;
  text: string;
  kind: CodeKind;
  fields: Record<string, string>;
  /** Names of the fields whose check digits do not add up. */
  problems: string[];
  box: BoundingBoxDto;
}

export interface DocumentSummaryDto {
  id: string;
  folderId: string;
  originalFileName: string;
  mimeType: string;
  fileSizeBytes: number;
  pageCount: number;
  status: DocumentStatus;
  hasFace: boolean;
  predictedType: DocumentCategory;
  confidence: number;
  confirmedType: DocumentCategory | null;
  isConfirmed: boolean;
  lockedByUserId: string | null;
  lockedByUsername: string | null;
  uploadedByUsername: string;
  createdAtUtc: string;
  linesToReview: number;
}

export interface DocumentDetailDto {
  id: string;
  folderId: string;
  folderName: string;
  originalFileName: string;
  mimeType: string;
  fileSizeBytes: number;
  pageCount: number;
  languageHint: string;
  status: DocumentStatus;
  errorMessage: string | null;
  hasFace: boolean;
  faceCount: number;
  predictedType: DocumentCategory;
  confidence: number;
  probabilities: Record<string, number>;
  explainability: ExplainabilityDto;
  confirmedType: DocumentCategory | null;
  isConfirmed: boolean;
  modelVersion: string;
  extractedFields: Record<string, unknown>;
  /** Names of the fields whose value a person typed in. */
  correctedFields: string[];
  lockedByUserId: string | null;
  lockedByUsername: string | null;
  lockAcquiredAtUtc: string | null;
  uploadedByUsername: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  pages: DocumentPageDto[];
  codes: DocumentCodeDto[];
  customFields: CustomFieldValueDto[];
}

export interface ApiKeyDto {
  id: string;
  name: string;
  /** The first characters, to tell keys apart. */
  prefix: string;
  createdAtUtc: string;
  lastUsedAtUtc: string | null;
}

export type WebhookError = 'blocked_address' | 'timeout' | 'connection' | 'status';

export interface WebhookDeliveryDto {
  id: string;
  event: string;
  status: 'Pending' | 'Delivered' | 'Failed';
  attempts: number;
  statusCode: number | null;
  error: WebhookError | null;
  createdAtUtc: string;
  nextAttemptAtUtc: string | null;
}

export interface WebhookDto {
  id: string;
  url: string;
  createdAtUtc: string;
  /** The latest ones, newest first. */
  deliveries: WebhookDeliveryDto[];
}

export interface UpdateLineItemDto {
  id: string;
  text: string;
}

export interface ReviewLineDto {
  lineId: string;
  documentId: string;
  documentName: string;
  folderName: string;
  pageNumber: number;
  lineIndex: number;
  pageWidth: number;
  pageHeight: number;
  imageUrl: string;
  text: string;
  confidence: number;
  box: BoundingBoxDto;
}

export interface ReviewQueueDto {
  total: number;
  lines: ReviewLineDto[];
}

export interface ReadingAccuracyDto {
  checkedLines: number;
  correctedLines: number;
  characterAccuracy: number | null;
  waitingLines: number;
}

export interface SearchMatchDto {
  lineId: string;
  pageNumber: number;
  lineIndex: number;
  text: string;
}

export interface SearchResultDto {
  documentId: string;
  documentName: string;
  folderName: string;
  matches: SearchMatchDto[];
}

export interface ActiveLearningResultDto {
  accepted: boolean;
  deduplicated: boolean;
  contentHash: string;
  totalActiveSamples: number;
  retrained: boolean;
  modelVersion: string;
}

export interface ConfirmTypeResponse {
  document: DocumentDetailDto;
  activeLearning: ActiveLearningResultDto;
}

export interface ViewerPresenceDto {
  userId: string;
  username: string;
}

export interface LockStateDto {
  documentId: string;
  isLocked: boolean;
  lockedByUserId: string | null;
  lockedByUsername: string | null;
  acquiredAtUtc: string | null;
}

export interface ClassMetricDto {
  precision: number;
  recall: number;
  f1: number;
  support: number;
}

export interface ModelVersionSummaryDto {
  modelVersion: string;
  totalSamples: number;
  accuracy: number;
  macroF1: number;
  trainedAtUtc: string;
}

export interface ModelMetricsDto {
  modelVersion: string;
  totalSamples: number;
  seedSamples: number;
  activeLearningSamples: number;
  classCounts: Record<string, number>;
  accuracy: number;
  macroF1: number;
  labels: string[];
  perClass: Record<string, ClassMetricDto>;
  confusionMatrix: number[][];
  trainedAtUtc: string;
  history: ModelVersionSummaryDto[];
}
