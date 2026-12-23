import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ArrowLeft,
  ChevronDown,
  Download,
  Loader2,
  Lock,
  LockOpen,
  RefreshCw,
  Save,
  ScanFace,
  Unlock,
  Users,
} from 'lucide-react';
import { Link, useParams } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import { StatusBadge } from '../components/common/CategoryBadge';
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
  LanguageHint,
} from '../types/api';
import { buildLineTextMap, mergeUnsavedEdits } from './documentEdits';

export function DocumentStudioPage() {
  const { id } = useParams<{ id: string }>();
  const { accessToken, user } = useAuth();

  const [doc, setDoc] = useState<DocumentDetailDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [banner, setBanner] = useState<string | null>(null);

  const [currentPage, setCurrentPage] = useState(1);
  const [hoveredLineIndex, setHoveredLineIndex] = useState<number | null>(null);
  const [editedTexts, setEditedTexts] = useState<Record<string, string>>({});
  const [activeTab, setActiveTab] = useState<'lines' | 'fields'>('lines');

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
      setCurrentPage(1);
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
  }, [id, setLockState]);

  useEffect(() => {
    void loadDocument();
  }, [loadDocument]);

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
  const isReadOnly = Boolean(lockedByOtherUsername);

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
          setBanner('Edit lock acquired for 15 minutes.');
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
        setBanner('Edit lock released.');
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
      setBanner('OCR lines saved and ML classification refreshed.');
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
          ? 'Changes saved and edit lock released.'
          : 'Edit lock released.',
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
      !window.confirm('Re-running OCR replaces every line and discards your unsaved edits. Continue?')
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
      setCurrentPage(1);
      setBanner('Re-ran OCR, vision face detection, and ML classification.');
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

  const handleExport = async (format: 'json' | 'md' | 'txt') => {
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
      <div className="flex h-[75vh] items-center justify-center text-sm text-slate-400">
        <Loader2 className="mr-2 h-5 w-5 animate-spin text-indigo-400" />
        Loading Document Studio...
      </div>
    );
  }

  if (!doc) {
    return (
      <div className="mx-auto max-w-xl px-4 py-16 text-center">
        <p className="text-sm text-rose-300">{error ?? 'Document not found.'}</p>
        <Link
          to="/workspace"
          className="mt-4 inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-xs font-medium text-slate-200 hover:bg-slate-800"
        >
          <ArrowLeft className="h-3.5 w-3.5" />
          Back to Workspace
        </Link>
      </div>
    );
  }

  const displayViewers =
    viewers.length > 0
      ? viewers
      : user
        ? [{ userId: user.id, username: user.username }]
        : [];

  return (
    <div className="mx-auto flex max-w-[1600px] flex-col gap-4 px-4 py-4 sm:px-6">
      {/* Studio Top Bar */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-slate-800 bg-slate-900/80 px-4 py-3">
        <div className="flex min-w-0 items-center gap-3">
          <Link
            to="/workspace"
            className="inline-flex items-center gap-1 rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs font-medium text-slate-300 transition hover:border-slate-600 hover:text-white"
          >
            <ArrowLeft className="h-3.5 w-3.5" />
            <span>Workspace</span>
          </Link>

          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-2">
              <h1 className="truncate text-sm font-bold text-white sm:text-base">
                {doc.originalFileName}
              </h1>
              <StatusBadge status={doc.status} />
              {doc.hasFace && (
                <span className="inline-flex items-center gap-1 rounded-full border border-sky-500/40 bg-sky-500/15 px-2 py-0.5 text-[11px] font-medium text-sky-300">
                  <ScanFace className="h-3 w-3" />
                  Face Detected ({doc.faceCount})
                </span>
              )}
            </div>
            <p className="text-[11px] text-slate-400">
              Folder: {doc.folderName || 'Workspace'} &bull; {doc.pageCount}{' '}
              {doc.pageCount === 1 ? 'page' : 'pages'} &bull; Uploaded by @{doc.uploadedByUsername}
            </p>
          </div>
        </div>

        {/* Collaboration, Lock, Re-run & Export Controls */}
        <div className="flex flex-wrap items-center gap-2">
          {/* Live Viewers */}
          <div
            className="flex items-center gap-1.5 rounded-xl border border-slate-800 bg-slate-950/80 px-2.5 py-1.5"
            title={`SignalR status: ${connectionStatus}`}
          >
            <span
              className={`h-2 w-2 rounded-full ${
                connectionStatus === 'connected'
                  ? 'bg-emerald-400'
                  : connectionStatus === 'reconnecting' || connectionStatus === 'connecting'
                    ? 'bg-amber-400 animate-pulse'
                    : 'bg-slate-500'
              }`}
            />
            <Users className="h-3.5 w-3.5 text-slate-400" />
            <div className="flex items-center gap-1">
              {displayViewers.map((v) => (
                <span
                  key={v.userId}
                  className="rounded-md bg-slate-800 px-1.5 py-0.5 text-[11px] font-medium text-slate-200"
                >
                  @{v.username}
                </span>
              ))}
            </div>
          </div>

          {/* Lock Status Pill */}
          {lockedByOtherUsername ? (
            <span className="inline-flex items-center gap-1.5 rounded-xl border border-amber-500/40 bg-amber-500/15 px-3 py-1.5 text-xs font-semibold text-amber-200">
              <Lock className="h-3.5 w-3.5" />
              Locked by {lockedByOtherUsername}
            </span>
          ) : isLockedByMe ? (
            <span className="inline-flex items-center gap-1.5 rounded-xl border border-emerald-500/40 bg-emerald-500/15 px-3 py-1.5 text-xs font-semibold text-emerald-200">
              <Lock className="h-3.5 w-3.5" />
              Editing (Locked by you)
            </span>
          ) : (
            <span className="inline-flex items-center gap-1.5 rounded-xl border border-slate-700 bg-slate-800/70 px-3 py-1.5 text-xs font-medium text-slate-300">
              <Unlock className="h-3.5 w-3.5" />
              Unlocked
            </span>
          )}

          {/* Lock / Save & Unlock Actions */}
          {!isLocked && (
            <button
              type="button"
              disabled={locking}
              onClick={() => void handleAcquireLock()}
              className="inline-flex items-center gap-1.5 rounded-xl border border-indigo-500/40 bg-indigo-500/15 px-3 py-1.5 text-xs font-semibold text-indigo-200 transition hover:bg-indigo-500/25 disabled:opacity-50"
            >
              <Lock className="h-3.5 w-3.5" />
              <span>{locking ? 'Locking...' : 'Acquire Edit Lock'}</span>
            </button>
          )}

          {isLockedByMe && (
            <>
              <button
                type="button"
                disabled={saving || locking}
                onClick={() => void handleSaveAndUnlock()}
                className="inline-flex items-center gap-1.5 rounded-xl bg-emerald-600 px-3 py-1.5 text-xs font-semibold text-white transition hover:bg-emerald-500 disabled:opacity-50"
              >
                <Save className="h-3.5 w-3.5" />
                <span>Save &amp; Unlock</span>
              </button>
              <button
                type="button"
                disabled={locking || saving}
                onClick={() => void handleReleaseLock()}
                title="Release Lock"
                className="inline-flex items-center gap-1 rounded-xl border border-slate-700 bg-slate-800 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition hover:bg-slate-700 disabled:opacity-50"
              >
                <LockOpen className="h-3.5 w-3.5" />
              </button>
            </>
          )}

          {/* Re-run OCR */}
          <div className="flex items-center rounded-xl border border-slate-700 bg-slate-950">
            <select
              aria-label="OCR language hint"
              value={reanalyzeHint}
              disabled={isReadOnly || reanalyzing}
              onChange={(e) => setReanalyzeHint(e.target.value as LanguageHint)}
              className="rounded-l-xl bg-transparent px-2 py-1.5 text-xs text-slate-200 outline-none disabled:opacity-50"
            >
              <option value="auto" className="bg-slate-900">
                auto
              </option>
              <option value="eng" className="bg-slate-900">
                eng
              </option>
              <option value="srp_latn" className="bg-slate-900">
                srp_latn
              </option>
              <option value="srp" className="bg-slate-900">
                srp
              </option>
              <option value="multilingual" className="bg-slate-900">
                multilingual
              </option>
            </select>
            <button
              type="button"
              disabled={isReadOnly || reanalyzing}
              onClick={() => void handleReanalyze()}
              className="inline-flex items-center gap-1.5 rounded-r-xl border-l border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-semibold text-slate-100 transition hover:bg-slate-700 disabled:cursor-not-allowed disabled:opacity-50"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${reanalyzing ? 'animate-spin' : ''}`} />
              <span>{reanalyzing ? 'Re-running...' : 'Re-run OCR'}</span>
            </button>
          </div>

          {/* Export Dropdown */}
          <div className="relative">
            <button
              type="button"
              onClick={() => setExportMenuOpen((o) => !o)}
              className="inline-flex items-center gap-1.5 rounded-xl border border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-semibold text-slate-100 transition hover:bg-slate-700"
            >
              <Download className="h-3.5 w-3.5" />
              <span>Export</span>
              <ChevronDown className="h-3.5 w-3.5" />
            </button>
            {exportMenuOpen && (
              <div className="absolute right-0 z-20 mt-1.5 w-40 rounded-xl border border-slate-700 bg-slate-900 p-1 shadow-xl">
                {(['json', 'md', 'txt'] as const).map((fmt) => (
                  <button
                    key={fmt}
                    type="button"
                    onClick={() => void handleExport(fmt)}
                    className="flex w-full items-center justify-between rounded-lg px-3 py-1.5 text-left text-xs font-medium text-slate-200 transition hover:bg-slate-800"
                  >
                    <span>
                      {fmt === 'json'
                        ? 'JSON Data'
                        : fmt === 'md'
                          ? 'Markdown'
                          : 'Plain Text'}
                    </span>
                    <span className="font-mono text-[10px] uppercase text-slate-400">.{fmt}</span>
                  </button>
                ))}
              </div>
            )}
          </div>
        </div>
      </div>

      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-500/10 px-4 py-2.5 text-xs text-rose-200">
          {error}
        </div>
      )}

      {banner && (
        <div className="rounded-xl border border-emerald-500/40 bg-emerald-500/10 px-4 py-2.5 text-xs text-emerald-200">
          {banner}
        </div>
      )}

      {/* Split-Screen Document Studio */}
      <div className="grid grid-cols-1 gap-4 lg:grid-cols-12">
        {/* Left Pane: Interactive SVG Page Canvas */}
        <div className="min-h-[540px] lg:col-span-7">
          <InteractivePageCanvas
            page={activePage}
            pageCount={doc.pageCount}
            currentPage={currentPage}
            onPageChange={setCurrentPage}
            accessToken={accessToken}
            hoveredLineIndex={hoveredLineIndex}
            onHoverLine={setHoveredLineIndex}
            onSelectLine={(lineIdx) => {
              setActiveTab('lines');
              setHoveredLineIndex(lineIdx);
            }}
          />
        </div>

        {/* Right Pane: Classification + OCR Lines / Extracted Fields */}
        <div className="flex flex-col gap-4 lg:col-span-5">
          <ClassificationCard
            predictedType={doc.predictedType}
            confirmedType={doc.confirmedType}
            isConfirmed={doc.isConfirmed}
            confidence={doc.confidence}
            probabilities={doc.probabilities}
            explainability={doc.explainability}
            modelVersion={doc.modelVersion}
            disabled={isReadOnly}
            confirming={confirming}
            activeLearningResult={activeLearningResult}
            onConfirmType={handleConfirmType}
          />

          <div className="flex flex-1 flex-col overflow-hidden rounded-xl border border-slate-800 bg-slate-900/75">
            <div className="flex border-b border-slate-800 bg-slate-950/50 px-3 pt-2">
              <button
                type="button"
                onClick={() => setActiveTab('lines')}
                className={`border-b-2 px-3 py-2 text-xs font-semibold transition ${
                  activeTab === 'lines'
                    ? 'border-indigo-500 text-indigo-300'
                    : 'border-transparent text-slate-400 hover:text-slate-200'
                }`}
              >
                OCR Lines ({activePage?.lines.length ?? 0})
              </button>
              <button
                type="button"
                onClick={() => setActiveTab('fields')}
                className={`border-b-2 px-3 py-2 text-xs font-semibold transition ${
                  activeTab === 'fields'
                    ? 'border-indigo-500 text-indigo-300'
                    : 'border-transparent text-slate-400 hover:text-slate-200'
                }`}
              >
                Extracted Fields ({Object.keys(doc.extractedFields ?? {}).length})
              </button>
            </div>

            <div className="max-h-[540px] flex-1 overflow-y-auto p-4">
              {activeTab === 'lines' ? (
                <OcrLinesEditor
                  lines={activePage?.lines ?? []}
                  editedTexts={editedTexts}
                  onChangeLine={(lineId, text) =>
                    setEditedTexts((prev) => ({ ...prev, [lineId]: text }))
                  }
                  hoveredLineIndex={hoveredLineIndex}
                  onHoverLine={setHoveredLineIndex}
                  disabled={isReadOnly}
                  lockedByOtherUsername={lockedByOtherUsername}
                  onSave={() => void handleSaveLines()}
                  saving={saving}
                  hasUnsavedChanges={hasUnsavedChanges}
                />
              ) : (
                <ExtractedFieldsPanel extractedFields={doc.extractedFields} />
              )}
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
