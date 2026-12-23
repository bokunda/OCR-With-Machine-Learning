import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { Loader2, Lock, Plus, Trash2, Upload } from 'lucide-react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { apiClient, buildProtectedImageUrl } from '../api/client';
import { categoryLabel, Confidence } from '../components/common/CategoryBadge';
import { FolderFields } from '../components/folders/FolderFields';
import { FolderSharing } from '../components/folders/FolderSharing';
import { UploadModal } from '../components/folders/UploadModal';
import { useAuth } from '../context/AuthContext';
import type {
  DocumentCategory,
  DocumentDetailDto,
  DocumentSummaryDto,
  FolderDto,
} from '../types/api';
import { isBeingRead, READING_POLL_MS } from './documentStatus';
import { errorText, useT } from '../i18n';

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

const TYPE_FILTERS = ['ALL', 'IdCard', 'Document', 'Form', 'Invoice', 'Unknown'] as const;

export function WorkspacePage() {
  const t = useT();
  const navigate = useNavigate();
  const { accessToken } = useAuth();
  const [searchParams] = useSearchParams();
  const initialFolderId = searchParams.get('folder');

  const [folders, setFolders] = useState<FolderDto[]>([]);
  const [selectedFolderId, setSelectedFolderId] = useState<string | null>(null);
  const [documents, setDocuments] = useState<DocumentSummaryDto[]>([]);
  const [loadingFolders, setLoadingFolders] = useState(true);
  const [loadingDocs, setLoadingDocs] = useState(false);

  const [newFolderName, setNewFolderName] = useState('');
  const [creatingFolder, setCreatingFolder] = useState(false);
  const [showNewFolderForm, setShowNewFolderForm] = useState(false);

  const [searchQuery, setSearchQuery] = useState('');
  const [categoryFilter, setCategoryFilter] = useState<'ALL' | DocumentCategory>('ALL');
  const [uploadOpen, setUploadOpen] = useState(false);
  const [exportMenuOpen, setExportMenuOpen] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const selectedFolder = useMemo(
    () => folders.find((f) => f.id === selectedFolderId) ?? null,
    [folders, selectedFolderId],
  );

  const loadFolders = useCallback(async (preferredFolderId?: string | null) => {
    setLoadingFolders(true);
    setError(null);
    try {
      const data = await apiClient.getFolders();
      setFolders(data);
      setSelectedFolderId((current) => {
        const candidate = preferredFolderId ?? current;
        if (candidate && data.some((f) => f.id === candidate)) {
          return candidate;
        }
        return data[0]?.id ?? null;
      });
    } catch (err) {
      setError(errorText(err, (t) => t.workspace.loadFoldersFailed));
    } finally {
      setLoadingFolders(false);
    }
  }, []);

  const loadDocuments = useCallback(async (folderId: string) => {
    setLoadingDocs(true);
    setError(null);
    try {
      const docs = await apiClient.getFolderDocuments(folderId);
      setDocuments(docs);
    } catch (err) {
      setError(errorText(err, (t) => t.workspace.loadDocumentsFailed));
    } finally {
      setLoadingDocs(false);
    }
  }, []);

  useEffect(() => {
    void loadFolders(initialFolderId);
  }, [loadFolders, initialFolderId]);

  useEffect(() => {
    if (!selectedFolderId) {
      setDocuments([]);
      return;
    }
    void loadDocuments(selectedFolderId);
  }, [selectedFolderId, loadDocuments]);

  const anyBeingRead = documents.some((doc) => isBeingRead(doc.status));
  useEffect(() => {
    if (!anyBeingRead || !selectedFolderId) return;
    let cancelled = false;
    const timer = window.setInterval(() => {
      apiClient
        .getFolderDocuments(selectedFolderId)
        .then((docs) => {
          if (!cancelled) setDocuments(docs);
        })
        .catch(() => {
          // Try again on the next tick.
        });
    }, READING_POLL_MS);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [anyBeingRead, selectedFolderId]);

  const handleExport = async (folder: FolderDto, format: 'csv' | 'xlsx') => {
    setExportMenuOpen(false);
    setError(null);
    try {
      await apiClient.exportFolder(folder.id, format);
    } catch (err) {
      setError(errorText(err, (t) => t.workspace.exportFailed));
    }
  };

  const handleCreateFolder = async (e: FormEvent) => {
    e.preventDefault();
    const trimmed = newFolderName.trim();
    if (!trimmed) return;
    setCreatingFolder(true);
    setError(null);
    try {
      const created = await apiClient.createFolder(trimmed);
      setNewFolderName('');
      setShowNewFolderForm(false);
      await loadFolders(created.id);
    } catch (err) {
      setError(errorText(err, (t) => t.workspace.createFailed));
    } finally {
      setCreatingFolder(false);
    }
  };

  const handleDeleteFolder = async (folder: FolderDto) => {
    if (!window.confirm(t.workspace.confirmDeleteFolder(folder.name, folder.documentCount))) {
      return;
    }
    setError(null);
    try {
      await apiClient.deleteFolder(folder.id);
      await loadFolders(selectedFolderId === folder.id ? null : selectedFolderId);
    } catch (err) {
      setError(errorText(err, (t) => t.workspace.deleteFolderFailed));
    }
  };

  const handleDeleteDocument = async (doc: DocumentSummaryDto) => {
    if (!window.confirm(t.workspace.confirmDeleteDocument(doc.originalFileName))) {
      return;
    }
    setError(null);
    try {
      await apiClient.deleteDocument(doc.id);
      if (selectedFolderId) {
        await Promise.all([loadDocuments(selectedFolderId), loadFolders(selectedFolderId)]);
      }
    } catch (err) {
      setError(errorText(err, (t) => t.workspace.deleteDocumentFailed));
    }
  };

  const handleUploaded = async (createdDocs: DocumentDetailDto[], hadFailures: boolean) => {
    if (selectedFolderId) {
      await Promise.all([loadDocuments(selectedFolderId), loadFolders(selectedFolderId)]);
    }
    if (createdDocs.length === 1 && !hadFailures) {
      navigate(`/documents/${createdDocs[0].id}`);
    }
  };

  const filteredDocuments = useMemo(() => {
    return documents.filter((doc) => {
      const matchesCategory =
        categoryFilter === 'ALL' ||
        doc.predictedType === categoryFilter ||
        doc.confirmedType === categoryFilter;
      const matchesSearch =
        !searchQuery.trim() ||
        doc.originalFileName.toLowerCase().includes(searchQuery.trim().toLowerCase());
      return matchesCategory && matchesSearch;
    });
  }, [documents, categoryFilter, searchQuery]);

  const totalPages = filteredDocuments.reduce((sum, doc) => sum + doc.pageCount, 0);
  const totalBytes = filteredDocuments.reduce((sum, doc) => sum + doc.fileSizeBytes, 0);
  const isFiltered = categoryFilter !== 'ALL' || searchQuery.trim() !== '';

  return (
    <div className="mx-auto flex w-full max-w-[1500px] flex-1 flex-col px-0 pt-4 sm:px-8 sm:pb-10">
      {/* Folders are the index tabs on the edge of the book. */}
      <nav aria-label={t.workspace.folders} className="flex items-end gap-1 overflow-x-auto px-3 pt-1 sm:px-6">
        {folders.map((folder) => {
          const active = folder.id === selectedFolderId;
          return (
            <button
              key={folder.id}
              type="button"
              aria-current={active ? 'true' : undefined}
              onClick={() => setSelectedFolderId(folder.id)}
              className={`max-w-64 shrink-0 truncate border-2 border-b-0 border-ink px-4 font-bold ${
                active
                  ? 'relative z-10 -mb-0.5 bg-sheet pt-2.5 pb-3'
                  : 'bg-rule/60 pt-1.5 pb-2 hover:bg-marker'
              }`}
            >
              {folder.name}
              <span className="ml-2 font-mono text-xs font-normal">{folder.documentCount}</span>
            </button>
          );
        })}
        {showNewFolderForm ? (
          <form
            onSubmit={(e) => void handleCreateFolder(e)}
            className="flex shrink-0 items-center gap-3 border-2 border-b-0 border-dashed border-ink px-3 pb-1"
          >
            <input
              type="text"
              aria-label={t.workspace.newFolderName}
              autoFocus
              required
              maxLength={80}
              value={newFolderName}
              onChange={(e) => setNewFolderName(e.target.value)}
              onKeyDown={(e) => e.key === 'Escape' && setShowNewFolderForm(false)}
              placeholder={t.workspace.folderName}
              className="field w-44"
            />
            <button type="submit" disabled={creatingFolder} className="link">
              {creatingFolder ? t.workspace.creating : t.workspace.create}
            </button>
            <button type="button" onClick={() => setShowNewFolderForm(false)} className="link text-soft">
              {t.common.cancel}
            </button>
          </form>
        ) : (
          <button
            type="button"
            onClick={() => setShowNewFolderForm(true)}
            className="inline-flex shrink-0 items-center gap-1.5 px-4 pt-1.5 pb-2 font-semibold text-soft hover:text-ink"
          >
            <Plus className="h-4 w-4" />
            {t.workspace.newFolder}
          </button>
        )}
      </nav>

      <section className="flex-1 border-y-2 border-ink bg-sheet pb-10 sm:border-x-2">
        {loadingFolders && folders.length === 0 ? (
          <p className="flex items-center gap-2 p-10 text-soft">
            <Loader2 className="h-5 w-5 animate-spin" />
            {t.workspace.opening}
          </p>
        ) : !selectedFolder ? (
          <div className="px-6 py-16 sm:px-12">
            {error && <div className="notice notice-error mb-6">{error}</div>}
            <h1 className="heading text-6xl">{t.workspace.startTitle}</h1>
            <p className="mt-3 max-w-[48ch] text-lg text-soft">{t.workspace.startText}</p>
            <button type="button" onClick={() => setShowNewFolderForm(true)} className="btn btn-solid mt-6">
              {t.workspace.createFolder}
            </button>
          </div>
        ) : (
          <>
            <header className="flex flex-wrap items-end justify-between gap-x-8 gap-y-5 px-4 pt-8 pb-6 sm:px-8">
              <div className="min-w-0">
                <h1 className="heading text-[clamp(3rem,7vw,6rem)] break-words">{selectedFolder.name}</h1>
                <FolderSharing
                  key={selectedFolder.id}
                  folder={selectedFolder}
                  onChanged={() => void loadFolders(selectedFolder.id)}
                  onDelete={() => void handleDeleteFolder(selectedFolder)}
                />
                <FolderFields
                  key={`fields-${selectedFolder.id}`}
                  folder={selectedFolder}
                  onChanged={() => void loadFolders(selectedFolder.id)}
                />
              </div>
              <div className="flex flex-wrap items-center gap-3">
                {documents.length > 0 && (
                  <div className="relative">
                    <button
                      type="button"
                      aria-expanded={exportMenuOpen}
                      onClick={() => setExportMenuOpen((o) => !o)}
                      className="btn text-lg"
                    >
                      {t.common.export}
                    </button>
                    {exportMenuOpen && (
                      <div className="absolute left-0 z-20 -mt-0.5 w-44 border-2 border-ink bg-sheet sm:right-0 sm:left-auto">
                        {(
                          [
                            ['xlsx', 'Excel'],
                            ['csv', 'CSV'],
                          ] as const
                        ).map(([format, label]) => (
                          <button
                            key={format}
                            type="button"
                            onClick={() => void handleExport(selectedFolder, format)}
                            className="block w-full px-4 py-2 text-left font-semibold hover:bg-marker"
                          >
                            {label}
                          </button>
                        ))}
                      </div>
                    )}
                  </div>
                )}
                <button type="button" onClick={() => setUploadOpen(true)} className="btn btn-solid text-lg">
                  <Upload className="h-4 w-4" />
                  {t.workspace.upload}
                </button>
              </div>
            </header>

            <div className="flex flex-wrap items-center gap-x-8 gap-y-3 border-t-2 border-ink px-4 py-3 sm:px-8">
              <input
                type="search"
                aria-label={t.workspace.find}
                value={searchQuery}
                onChange={(e) => setSearchQuery(e.target.value)}
                placeholder={t.workspace.find}
                className="field max-w-64"
              />
              <div className="flex flex-wrap gap-x-5 gap-y-1" role="group" aria-label={t.workspace.filter}>
                {TYPE_FILTERS.map((cat) => (
                  <button
                    key={cat}
                    type="button"
                    aria-pressed={categoryFilter === cat}
                    onClick={() => setCategoryFilter(cat)}
                    className={`px-1.5 py-1 font-semibold ${
                      categoryFilter === cat ? 'bg-marker' : 'text-soft hover:text-ink'
                    }`}
                  >
                    {cat === 'ALL' ? t.common.allTypes : categoryLabel(t, cat)}
                  </button>
                ))}
              </div>
            </div>

            {error && <div className="notice notice-error mx-4 mb-4 sm:mx-8">{error}</div>}

            {loadingDocs && documents.length === 0 ? (
              <p className="flex items-center gap-2 border-t border-rule px-8 py-12 text-soft">
                <Loader2 className="h-5 w-5 animate-spin" />
                {t.workspace.loadingDocuments}
              </p>
            ) : filteredDocuments.length === 0 ? (
              <div className="border-t border-rule px-4 py-14 sm:px-8">
                <p className="heading text-4xl">{isFiltered ? t.workspace.noMatch : t.workspace.noEntries}</p>
                <p className="mt-2 max-w-[52ch] text-soft">
                  {isFiltered ? t.workspace.noMatchHint : t.workspace.noEntriesHint}
                </p>
              </div>
            ) : (
              <>
                <ol className="border-t border-rule">
                  {filteredDocuments.map((doc, idx) => (
                    <li
                      key={doc.id}
                      className="group relative flex items-stretch border-b border-rule hover:bg-marker/35"
                    >
                      <span className="hidden w-16 shrink-0 self-center text-right font-mono text-sm text-soft sm:block">
                        {idx + 1}
                      </span>
                      <span className="hidden w-4 shrink-0 border-r-[6px] border-double border-margin sm:block" />

                      <div className="grid min-w-0 flex-1 grid-cols-[4.5rem_1fr_auto] items-center gap-x-4 gap-y-1 px-4 py-3 md:grid-cols-[5.5rem_minmax(0,1fr)_9rem_5rem_8rem] sm:px-6">
                        <span className="row-span-2 flex h-16 items-center justify-center overflow-hidden border border-ink bg-white md:row-span-1">
                          {doc.pageCount > 0 ? (
                            <img
                              src={buildProtectedImageUrl(
                                `/api/documents/${doc.id}/pages/1/image`,
                                accessToken,
                              )}
                              alt=""
                              loading="lazy"
                              className="h-full w-full object-cover object-top"
                            />
                          ) : (
                            isBeingRead(doc.status) && <Loader2 className="h-5 w-5 animate-spin text-soft" />
                          )}
                        </span>

                        <span className="min-w-0">
                          <Link
                            to={`/documents/${doc.id}`}
                            title={doc.originalFileName}
                            className="block truncate text-xl font-bold after:absolute after:inset-0"
                          >
                            {doc.originalFileName}
                          </Link>
                          <span className="block text-sm text-soft">
                            {doc.uploadedByUsername || t.workspace.deletedAccount},{' '}
                            {new Date(doc.createdAtUtc).toLocaleDateString(t.locale)}
                            {doc.hasFace && `, ${t.workspace.faceFound}`}
                            {isBeingRead(doc.status) && <strong>, {t.workspace.reading}</strong>}
                            {doc.status === 'Failed' && (
                              <strong className="text-poor">, {t.workspace.couldNotRead}</strong>
                            )}
                            {doc.status === 'Ready' && doc.linesToReview > 0 && (
                              <strong className="text-fair">, {t.workspace.toCheck(doc.linesToReview)}</strong>
                            )}
                            {doc.lockedByUsername && (
                              <strong className="text-fair">
                                {' '}
                                <Lock className="mb-0.5 inline h-3.5 w-3.5" /> {t.workspace.isEditing(doc.lockedByUsername)}
                              </strong>
                            )}
                          </span>
                        </span>

                        {doc.pageCount > 0 && (
                          <>
                            <span className="col-start-2 md:col-start-auto">
                              <span className="font-semibold">
                                {categoryLabel(t, doc.confirmedType ?? doc.predictedType)}
                              </span>
                              <span className="ml-2 text-sm text-soft md:ml-0 md:block">
                                {doc.isConfirmed ? t.workspace.confirmed : t.workspace.predicted}
                              </span>
                            </span>
                            <span className="col-start-3 row-start-1 md:col-start-auto md:row-start-auto">
                              <Confidence value={doc.confidence} />
                            </span>
                            <span className="hidden text-right font-mono text-xs leading-5 text-soft md:block">
                              {t.workspace.pages(doc.pageCount)}
                              <br />
                              {formatBytes(doc.fileSizeBytes)}
                            </span>
                          </>
                        )}
                      </div>

                      <button
                        type="button"
                        onClick={() => void handleDeleteDocument(doc)}
                        aria-label={t.workspace.deleteNamed(doc.originalFileName)}
                        className="relative z-10 w-12 shrink-0 text-soft hover:text-poor sm:w-14"
                      >
                        <Trash2 className="mx-auto h-4 w-4" />
                      </button>
                    </li>
                  ))}
                </ol>
                <p className="flex justify-end px-4 pt-3 sm:px-8">
                  <span className="double-rule px-1 pb-1 font-mono text-sm">
                    {t.workspace.documents(filteredDocuments.length)}, {t.workspace.pages(totalPages)},{' '}
                    {formatBytes(totalBytes)}
                  </span>
                </p>
              </>
            )}
          </>
        )}
      </section>

      {selectedFolder && (
        <UploadModal
          open={uploadOpen}
          folderId={selectedFolder.id}
          folderName={selectedFolder.name}
          onClose={() => setUploadOpen(false)}
          onUploaded={(docs, hadFailures) => void handleUploaded(docs, hadFailures)}
        />
      )}
    </div>
  );
}
