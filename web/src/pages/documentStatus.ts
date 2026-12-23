import type { DocumentStatus } from '../types/api';

/** How often to ask again while the server is still reading a document. */
export const READING_POLL_MS = 1500;

export const isBeingRead = (status: DocumentStatus) => status === 'Pending' || status === 'Processing';
