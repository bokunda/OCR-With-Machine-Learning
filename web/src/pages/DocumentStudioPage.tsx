import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ArrowLeft, Loader2, Lock } from 'lucide-react';
import { flushSync } from 'react-dom';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import { categoryLabel } from '../components/common/CategoryBadge';
import { ClassificationCard } from '../components/studio/ClassificationCard';
import { ExtractedFieldsPanel } from '../components/studio/ExtractedFieldsPanel';
import { InteractivePageCanvas } from '../components/studio/InteractivePageCanvas';
import { OcrLinesEditor } from '../components/studio/OcrLinesEditor';
import { useAuth } from '../context/AuthContext';
import { useDocumentCollaboration } from '../hooks/useDocumentCollaboration';
import type {
  ActiveLearningResultDto,
  ConfirmedDocumentCategory,
  DocumentDetailDto,
  DocumentExportFormat,
  LanguageHint,
} from '../types/api';
import { isBeingRead, READING_POLL_MS } from './documentStatus';
import { buildLineTextMap, mergeUnsavedEdits } from './documentEdits';

export function DocumentStudioPage() {
  const { id } = useParams<{ id: string }>();
  const [searchParams] = useSearchParams();
  const lineParam = searchParams.get('line'); // "page-index", from a search result or the review queue
  const { accessToken, user } = useAuth();

  const [doc, setDoc] = useState<DocumentDetailDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [banner, setBanner] = useState<string | null>(null);

  const [currentPage, setCurrentPage] = useState(1);
  const [hoveredLineIndex, setHoveredLineIndex] = useState<number | null>(null);
  const [focusedLineIndex, setFocusedLineIndex] = useState<number | null>(null);
  const [editedTexts, setEditedTexts] = useState<Record<string, string>>({});
  const [activeTab, setActiveTab] = useState<'lines' | 'fields' | 'type'>('lines');

  const [saving, setSaving] = useState(false);
  const [locking, setLocking] = useState(false);
  const [reanalyzing, setReanalyzing] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const [reanalyzeHint, setReanalyzeHint] = useState<LanguageHint>('auto');
  const [exportMenuOpen, setExportMenuOpen] = useState(false);
  const [activeLearningResult, setActiveLearningResult] =
    useState<ActiveLearningResultDto | null>(null);

  const docRef = useRef(doc);
  docRef.current = doc;

  const applyDocument = useCallback((updated: DocumentDetailDto) => {
    const previous = docRef.current;
    setDoc(updated);
    setEditedTexts((prev) => mergeUnsavedEdits(previous, updated, prev));
  }, []);

  const handleRemoteDocumentUpdated = useCallback((updated: DocumentDetailDto) => {
    applyDocument(updated);
    setCurrentPage((p) => Math.min(p, Math.max(1, updated.pages.length)));
  }, [applyDocument]);

  const {
    viewers,
    lockState,
    setLockState,
    connectionStatus,
    isHubConnected,
    acquireLockViaHub,
    releaseLockViaHub,
  } = useDocumentCollaboration({
    documentId: id,
    accessToken,
    onDocumentUpdated: handleRemoteDocumentUpdated,
  });

  const loadDocument = useCallback(async () => {
    if (!id) return;
    setLoading(true);
    setError(null);
    try {
      const detail = await apiClient.getDocument(id);
      setDoc(detail);
      setEditedTexts(buildLineTextMap(detail));
      setReanalyzeHint((detail.languageHint as LanguageHint) || 'auto');
      const [page, lineIndex] = (lineParam ?? '').split('-').map(Number);
      const hasLine = detail.pages.some(
        (p) => p.pageNumber === page && p.lines.some((l) => l.lineIndex === lineIndex),
      );
      setCurrentPage(hasLine ? page : 1);
      setFocusedLineIndex(hasLine ? lineIndex : null);
      setLockState({
        documentId: detail.id,
        isLocked: Boolean(detail.lockedByUserId),
        lockedByUserId: detail.lockedByUserId,
        lockedByUsername: detail.lockedByUsername,
        acquiredAtUtc: detail.lockAcquiredAtUtc,
      });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to load document.');
    } finally {
      setLoading(false);
    }
  }, [id, lineParam, setLockState]);

  useEffect(() => {
    void loadDocument();
  }, [loadDocument]);

  // Beside the scan the transcript scrolls on its own; stacked on a phone, the scan stays in view instead.
  useEffect(() => {
    if (loading || !lineParam || !window.matchMedia?.('(min-width: 1024px)').matches) return;
    document
      .getElementById(`ocr-line-${lineParam.split('-')[1]}`)
      ?.scrollIntoView({ block: 'center' });
  }, [loading, lineParam]);

  const beingRead = doc !== null && isBeingRead(doc.status);
  const documentId = doc?.id;
  useEffect(() => {
    if (!beingRead || !documentId) return;
    let cancelled = false;
    const timer = window.setInterval(() => {
      apiClient
        .getDocument(documentId)
        .then((detail) => {
          if (!cancelled && !isBeingRead(detail.status)) handleRemoteDocumentUpdated(detail);
        })
        .catch(() => {
          // Try again on the next tick.
        });
    }, READING_POLL_MS);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [beingRead, documentId, handleRemoteDocumentUpdated]);

  const effectiveLock = useMemo(() => {
    if (lockState) return lockState;
    if (!doc) return null;
    return {
      documentId: doc.id,
      isLocked: Boolean(doc.lockedByUserId),
      lockedByUserId: doc.lockedByUserId,
      lockedByUsername: doc.lockedByUsername,
      acquiredAtUtc: doc.lockAcquiredAtUtc,
    };
  }, [lockState, doc]);

  const isLocked = Boolean(effectiveLock?.isLocked && effectiveLock.lockedByUserId);
  const isLockedByMe = Boolean(
    isLocked && user?.id && effectiveLock?.lockedByUserId === user.id,
  );
  const lockedByOtherUsername =
    isLocked && !isLockedByMe ? effectiveLock?.lockedByUsername || 'another user' : null;
  const isReadOnly = Boolean(lockedByOtherUsername) || beingRead;

  const activePage = useMemo(() => {
    if (!doc) return null;
    return doc.pages.find((p) => p.pageNumber === currentPage) ?? doc.pages[0] ?? null;
  }, [doc, currentPage]);

  const hasUnsavedChanges = useMemo(() => {
    if (!doc) return false;
    for (const page of doc.pages) {
      for (const line of page.lines) {
        if ((editedTexts[line.id] ?? line.text) !== line.text) {
          return true;
        }
      }
    }
    return false;
  }, [doc, editedTexts]);

  const handleAcquireLock = async () => {
    if (!doc) return;
    setLocking(true);
    setError(null);
    setBanner(null);
    try {
      const state = isHubConnected
        ? await acquireLockViaHub()
        : await apiClient.acquireLock(doc.id);
      if (state) {
        setLockState(state);
        if (state.isLocked && state.lockedByUserId !== user?.id) {
          setError(`Document is currently locked by ${state.lockedByUsername ?? 'another user'}.`);
        } else {
          setBanner('This document is yours to edit for 15 minutes.');
        }
      }
    } catch (err) {
      if (err instanceof ApiError && err.lockState) {
        setLockState(err.lockState);
      }
      setError(err instanceof ApiError ? err.message : 'Failed to acquire edit lock.');
    } finally {
      setLocking(false);
    }
  };

  const handleReleaseLock = async () => {
    if (!doc) return;
    setLocking(true);
    setError(null);
    try {
      const state = isHubConnected
        ? await releaseLockViaHub()
        : await apiClient.releaseLock(doc.id);
      if (state) {
        setLockState(state);
        setBanner('Editing finished. Others can edit now.');
      }
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to release lock.');
    } finally {
      setLocking(false);
    }
  };

  const saveLinesInternal = async (): Promise<DocumentDetailDto | null> => {
    if (!doc) return null;
    const updates = doc.pages.flatMap((page) =>
      page.lines.map((line) => ({
        id: line.id,
        text: editedTexts[line.id] ?? line.text,
      })),
    );
    const updated = await apiClient.updateDocumentLines(doc.id, updates);
    applyDocument(updated);
    return updated;
  };

  const handleSaveLines = async () => {
    if (!doc) return;
    setSaving(true);
    setError(null);
    setBanner(null);
    try {
      await saveLinesInternal();
      setBanner('Changes saved and the type checked again.');
    } catch (err) {
      if (err instanceof ApiError && err.lockState) {
        setLockState(err.lockState);
      }
      setError(err instanceof ApiError ? err.message : 'Failed to save OCR lines.');
    } finally {
      setSaving(false);
    }
  };

  const handleSaveAndUnlock = async () => {
    if (!doc) return;
    setSaving(true);
    setError(null);
    setBanner(null);
    try {
      if (hasUnsavedChanges) {
        await saveLinesInternal();
      }
      const state = isHubConnected
        ? await releaseLockViaHub()
        : await apiClient.releaseLock(doc.id);
      if (state) setLockState(state);
      setBanner(
        hasUnsavedChanges
          ? 'Changes saved. Others can edit now.'
          : 'Editing finished. Others can edit now.',
      );
    } catch (err) {
      if (err instanceof ApiError && err.lockState) {
        setLockState(err.lockState);
      }
      setError(err instanceof ApiError ? err.message : 'Failed to save and unlock.');
    } finally {
      setSaving(false);
    }
  };

  const handleReanalyze = async () => {
    if (!doc) return;
    if (
      hasUnsavedChanges &&
      !window.confirm('Reading again replaces every line and discards your unsaved changes. Continue?')
    ) {
      return;
    }
    setReanalyzing(true);
    setError(null);
    setBanner(null);
    try {
      const updated = await apiClient.reanalyzeDocument(doc.id, reanalyzeHint);
      setDoc(updated);
      setEditedTexts(buildLineTextMap(updated));
    } catch (err) {
      if (err instanceof ApiError && err.lockState) {
        setLockState(err.lockState);
      }
      setError(err instanceof ApiError ? err.message : 'Failed to reanalyze document.');
    } finally {
      setReanalyzing(false);
    }
  };

  const handleConfirmType = async (confirmedType: ConfirmedDocumentCategory) => {
    if (!doc) return;
    setConfirming(true);
    setError(null);
    setBanner(null);
    try {
      // The training sample is built from the saved text, so persist pending corrections first.
      if (hasUnsavedChanges) {
        await saveLinesInternal();
      }
      const res = await apiClient.confirmDocumentType(doc.id, confirmedType);
      applyDocument(res.document);
      setActiveLearningResult(res.activeLearning);
    } catch (err) {
      if (err instanceof ApiError && err.lockState) {
        setLockState(err.lockState);
      }
      setError(err instanceof ApiError ? err.message : 'Failed to confirm document type.');
    } finally {
      setConfirming(false);
    }
  };

  const handleSaveField = async (name: string, value: string | null): Promise<boolean> => {
    if (!doc) return false;
    setError(null);
    setBanner(null);
    try {
      applyDocument(await apiClient.updateDocumentFields(doc.id, { [name]: value }));
      return true;
    } catch (err) {
      if (err instanceof ApiError && err.lockState) {
        setLockState(err.lockState);
      }
      setError(err instanceof ApiError ? err.message : 'Failed to save the field.');
      return false;
    }
  };

  const handleExport = async (format: DocumentExportFormat) => {
    if (!doc) return;
    setExportMenuOpen(false);
    setError(null);
    try {
      const baseName = doc.originalFileName.replace(/\.[^.]+$/, '') || 'document';
      await apiClient.exportDocument(doc.id, format, baseName);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : `Failed to export ${format.toUpperCase()}.`);
    }
  };

  if (loading) {
    return (
      <p className="flex flex-1 items-center justify-center gap-2 text-lg text-soft">
        <Loader2 className="h-5 w-5 animate-spin" />
        Opening the document…
      </p>
    );
  }

  if (!doc) {
    return (
      <div className="mx-auto w-full max-w-[1500px] px-4 py-16 sm:px-8">
        <h1 className="heading text-6xl">This document can’t be opened</h1>
        <p className="mt-3 text-lg text-poor">{error ?? 'It may have been deleted.'}</p>
        <Link to="/workspace" className="btn mt-6">
          Back to documents
        </Link>
      </div>
    );
  }

  const otherViewers = viewers.filter((v) => v.userId !== user?.id);
  const connectionProblem = connectionStatus !== 'connected';
  const tabs = [
    { key: 'lines', label: 'Text', detail: String(activePage?.lines.length ?? 0) },
    { key: 'fields', label: 'Fields', detail: String(Object.keys(doc.extractedFields ?? {}).length) },
    { key: 'type', label: 'Type', detail: categoryLabel(doc.confirmedType ?? doc.predictedType) },
  ] as const;

  return (
    <div className="flex flex-1 flex-col lg:min-h-0">
      <header className="mx-auto flex w-full max-w-[1500px] flex-wrap items-end justify-between gap-x-8 gap-y-4 px-4 pt-2 pb-4 sm:px-8">
        <div className="min-w-0">
          <Link
            to={`/workspace?folder=${doc.folderId}`}
            className="inline-flex items-center gap-1.5 text-soft hover:text-ink"
          >
            <ArrowLeft className="h-4 w-4" />
            {doc.folderName || 'Documents'}
          </Link>
          <h1 className="heading mt-1 text-[clamp(2rem,4.5vw,3.5rem)] break-all">{doc.originalFileName}</h1>
          <p className="mt-1 text-soft">
            {beingRead && 'The text is being read. '}
            {isLockedByMe
              ? 'You are editing. Nobody else can change this document.'
              : lockedByOtherUsername
                ? `${lockedByOtherUsername} is editing.`
                : 'Nobody is editing.'}
            {otherViewers.length > 0 && ` Also here: ${otherViewers.map((v) => v.username).join(', ')}.`}
            {connectionProblem && ' Live updates are reconnecting.'}
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-3">
          {!isLocked && !beingRead && (
            <button
              type="button"
              disabled={locking}
              onClick={() => void handleAcquireLock()}
              className="btn btn-solid"
            >
              <Lock className="h-4 w-4" />
              {locking ? 'Reserving…' : 'Reserve for editing'}
            </button>
          )}
          {isLockedByMe && (
            <>
              <button
                type="button"
                disabled={saving || locking}
                onClick={() => void handleSaveAndUnlock()}
                className="btn btn-solid"
              >
                Save and finish
              </button>
              <button
                type="button"
                disabled={locking || saving}
                onClick={() => void handleReleaseLock()}
                className="link"
              >
                Finish without saving
              </button>
            </>
          )}

          <div className="flex">
            <select
              aria-label="Language of the text"
              value={reanalyzeHint}
              disabled={isReadOnly || reanalyzing}
              onChange={(e) => setReanalyzeHint(e.target.value as LanguageHint)}
              className="min-h-10 border-2 border-r-0 border-ink bg-transparent px-2 disabled:opacity-45"
            >
              <option value="auto">Any language</option>
              <option value="eng">English</option>
              <option value="srp_latn">Serbian, Latin</option>
              <option value="srp">Serbian, Cyrillic</option>
              <option value="multilingual">English and Serbian</option>
            </select>
            <button
              type="button"
              disabled={isReadOnly || reanalyzing}
              onClick={() => void handleReanalyze()}
              className="btn"
            >
              {(reanalyzing || beingRead) && <Loader2 className="h-4 w-4 animate-spin" />}
              {reanalyzing || beingRead ? 'Reading…' : 'Read again'}
            </button>
          </div>

          <div className="relative">
            <button
              type="button"
              aria-expanded={exportMenuOpen}
              onClick={() => setExportMenuOpen((o) => !o)}
              className="btn"
            >
              Export
            </button>
            {exportMenuOpen && (
              <div className="absolute right-0 z-20 -mt-0.5 w-44 border-2 border-ink bg-sheet">
                {(
                  [
                    ['pdf', 'Searchable PDF'],
                    ['txt', 'Plain text'],
                    ['md', 'Markdown'],
                    ['json', 'JSON'],
                  ] as const
                ).map(([format, label]) => (
                  <button
                    key={format}
                    type="button"
                    onClick={() => void handleExport(format)}
                    className="block w-full px-4 py-2 text-left font-semibold hover:bg-marker"
                  >
                    {label}
                  </button>
                ))}
              </div>
            )}
          </div>
        </div>
      </header>

      {(error || banner || doc.errorMessage) && (
        <div className="mx-auto w-full max-w-[1500px] space-y-2 px-4 pb-4 sm:px-8">
          {error && (
            <p role="alert" className="notice notice-error">
              {error}
            </p>
          )}
          {doc.errorMessage && <p className="notice notice-error">{doc.errorMessage}</p>}
          {banner && (
            <p role="status" className="notice">
              {banner}
            </p>
          )}
        </div>
      )}

      {/* The scan on a dark light-table, the transcript on ledger paper beside it. */}
      <div className="grid flex-1 border-t-2 border-ink lg:min-h-0 lg:grid-cols-[1.35fr_1fr] lg:grid-rows-[minmax(0,1fr)]">
        <div className="min-w-0 lg:min-h-0">
          <InteractivePageCanvas
            page={activePage}
            pageCount={doc.pageCount}
            currentPage={currentPage}
            onPageChange={setCurrentPage}
            accessToken={accessToken}
            hoveredLineIndex={hoveredLineIndex ?? focusedLineIndex}
            onHoverLine={setHoveredLineIndex}
            emptyMessage={beingRead ? 'Reading the document…' : undefined}
            onSelectLine={(lineIdx) => {
              flushSync(() => setActiveTab('lines'));
              const input = document.getElementById(`ocr-line-${lineIdx}`);
              input?.scrollIntoView({ block: 'center' });
              input?.focus({ preventScroll: true });
            }}
          />
        </div>

        <div className="flex min-w-0 flex-col bg-sheet lg:min-h-0 lg:border-l-2 lg:border-ink">
          <div role="tablist" aria-label="Document contents" className="flex border-b-2 border-ink">
            {tabs.map(({ key, label, detail }) => (
              <button
                key={key}
                type="button"
                role="tab"
                aria-selected={activeTab === key}
                onClick={() => setActiveTab(key)}
                className={`flex-1 border-r-2 border-ink px-3 py-3 text-lg font-bold last:border-r-0 ${
                  activeTab === key ? '' : 'bg-rule/60 hover:bg-marker'
                }`}
              >
                {label}
                <span className="ml-2 font-mono text-xs font-normal">{detail}</span>
              </button>
            ))}
          </div>

          <div role="tabpanel" className="min-h-0 flex-1 overflow-y-auto">
            {beingRead && doc.pages.length === 0 && (
              <p className="px-6 py-10 text-soft">The text will appear here in a moment.</p>
            )}
            {activeTab === 'lines' && !(beingRead && doc.pages.length === 0) && (
              <OcrLinesEditor
                lines={activePage?.lines ?? []}
                editedTexts={editedTexts}
                onChangeLine={(lineId, text) => setEditedTexts((prev) => ({ ...prev, [lineId]: text }))}
                hoveredLineIndex={hoveredLineIndex ?? focusedLineIndex}
                onHoverLine={setHoveredLineIndex}
                onFocusLine={setFocusedLineIndex}
                disabled={isReadOnly}
                lockedByOtherUsername={lockedByOtherUsername}
                onSave={() => void handleSaveLines()}
                saving={saving}
                hasUnsavedChanges={hasUnsavedChanges}
              />
            )}
            {activeTab === 'fields' && (
              <ExtractedFieldsPanel
                extractedFields={doc.extractedFields}
                correctedFields={doc.correctedFields}
                disabled={isReadOnly}
                onSaveField={handleSaveField}
              />
            )}
            {activeTab === 'type' && (
              <ClassificationCard
                predictedType={doc.predictedType}
                confirmedType={doc.confirmedType}
                isConfirmed={doc.isConfirmed}
                probabilities={doc.probabilities}
                explainability={doc.explainability}
                modelVersion={doc.modelVersion}
                disabled={isReadOnly}
                confirming={confirming}
                activeLearningResult={activeLearningResult}
                onConfirmType={handleConfirmType}
              />
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
