export type DocumentCategory = 'Unknown' | 'IdCard' | 'Document' | 'Form';
export type ConfirmedDocumentCategory = 'IdCard' | 'Document' | 'Form';
export type DocumentStatus = 'Pending' | 'Processing' | 'Ready' | 'Failed';
export type LanguageHint = 'auto' | 'eng' | 'srp_latn' | 'srp' | 'multilingual';

export interface UserDto {
  id: string;
  username: string;
  email: string;
  firstName: string;
  lastName: string;
}

export interface AuthResponse {
  accessToken: string;
  refreshToken: string;
  expiresAtUtc: string;
  user: UserDto;
}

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
  confidence: number;
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

export interface DocumentPageDto {
  pageNumber: number;
  width: number;
  height: number;
  imageUrl: string;
  faceBoxes: BoundingBoxDto[];
  lines: OcrLineItemDto[];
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
  lockedByUserId: string | null;
  lockedByUsername: string | null;
  lockAcquiredAtUtc: string | null;
  uploadedByUsername: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  pages: DocumentPageDto[];
}

export interface UpdateLineItemDto {
  id: string;
  text: string;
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
