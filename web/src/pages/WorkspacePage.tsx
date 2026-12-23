import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import {
  CheckCircle2,
  FileText,
  Folder,
  FolderPlus,
  Loader2,
  Lock,
  Plus,
  ScanFace,
  Search,
  Trash2,
  Upload,
} from 'lucide-react';
import { Link, useNavigate } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import {
  CategoryBadge,
  ConfidencePill,
  StatusBadge,
} from '../components/common/CategoryBadge';
import { UploadModal } from '../components/folders/UploadModal';
import type {
  DocumentCategory,
  DocumentDetailDto,
  DocumentSummaryDto,
  FolderDto,
} from '../types/api';

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

export function WorkspacePage() {
  const navigate = useNavigate();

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
      setError(err instanceof ApiError ? err.message : 'Failed to load workspace folders.');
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
      setError(err instanceof ApiError ? err.message : 'Failed to load folder documents.');
    } finally {
      setLoadingDocs(false);
    }
  }, []);

  useEffect(() => {
    void loadFolders();
  }, [loadFolders]);

  useEffect(() => {
    if (!selectedFolderId) {
      setDocuments([]);
      return;
    }
    void loadDocuments(selectedFolderId);
  }, [selectedFolderId, loadDocuments]);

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
      setError(err instanceof ApiError ? err.message : 'Failed to create folder.');
    } finally {
      setCreatingFolder(false);
    }
  };

  const handleDeleteFolder = async (folder: FolderDto) => {
    if (
      !window.confirm(
        `Delete folder "${folder.name}" and all ${folder.documentCount} documents inside it?`,
      )
    ) {
      return;
    }
    setError(null);
    try {
      await apiClient.deleteFolder(folder.id);
      await loadFolders(selectedFolderId === folder.id ? null : selectedFolderId);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to delete folder.');
    }
  };

  const handleDeleteDocument = async (doc: DocumentSummaryDto) => {
    if (!window.confirm(`Delete "${doc.originalFileName}"?`)) {
      return;
    }
    setError(null);
    try {
      await apiClient.deleteDocument(doc.id);
      if (selectedFolderId) {
        await Promise.all([loadDocuments(selectedFolderId), loadFolders(selectedFolderId)]);
      }
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to delete document.');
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

  return (
    <div className="mx-auto flex max-w-[1600px] flex-col gap-6 px-4 py-6 sm:px-6 lg:flex-row">
      {/* Sidebar: Virtual Folders */}
      <aside className="w-full shrink-0 lg:w-72">
        <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-4">
          <div className="mb-3 flex items-center justify-between">
            <h2 className="text-xs font-semibold uppercase tracking-wider text-slate-400">
              Virtual Folders
            </h2>
            <button
              type="button"
              onClick={() => setShowNewFolderForm((v) => !v)}
              className="inline-flex items-center gap-1 rounded-lg border border-slate-700 bg-slate-800 px-2 py-1 text-xs font-medium text-slate-200 transition hover:border-indigo-500/50 hover:text-white"
            >
              <FolderPlus className="h-3.5 w-3.5 text-indigo-400" />
              <span>New</span>
            </button>
          </div>

          {showNewFolderForm && (
            <form onSubmit={(e) => void handleCreateFolder(e)} className="mb-3 space-y-2">
              <input
                type="text"
                value={newFolderName}
                onChange={(e) => setNewFolderName(e.target.value)}
                placeholder="Folder name (e.g. Invoices Q4)"
                maxLength={80}
                required
                className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100 outline-none focus:border-indigo-500"
              />
              <div className="flex justify-end gap-1.5">
                <button
                  type="button"
                  onClick={() => setShowNewFolderForm(false)}
                  className="rounded-md px-2.5 py-1 text-xs text-slate-400 hover:text-slate-200"
                >
                  Cancel
                </button>
                <button
                  type="submit"
                  disabled={creatingFolder}
                  className="inline-flex items-center gap-1 rounded-md bg-indigo-600 px-2.5 py-1 text-xs font-semibold text-white hover:bg-indigo-500 disabled:opacity-50"
                >
                  <Plus className="h-3 w-3" />
                  <span>{creatingFolder ? 'Creating...' : 'Create'}</span>
                </button>
              </div>
            </form>
          )}

          {loadingFolders ? (
            <div className="flex items-center justify-center py-8 text-xs text-slate-400">
              <Loader2 className="mr-2 h-4 w-4 animate-spin" />
              Loading folders...
            </div>
          ) : folders.length === 0 ? (
            <div className="rounded-xl border border-dashed border-slate-800 p-4 text-center text-xs text-slate-400">
              No folders yet. Create your first folder to upload documents.
            </div>
          ) : (
            <ul className="space-y-1">
              {folders.map((folder) => {
                const active = folder.id === selectedFolderId;
                return (
                  <li key={folder.id} className="group flex items-center gap-1">
                    <button
                      type="button"
                      onClick={() => setSelectedFolderId(folder.id)}
                      className={`flex min-w-0 flex-1 items-center justify-between gap-2 rounded-xl px-3 py-2 text-left text-xs transition ${
                        active
                          ? 'bg-indigo-500/15 font-semibold text-indigo-200 ring-1 ring-indigo-500/35'
                          : 'text-slate-300 hover:bg-slate-800/70'
                      }`}
                    >
                      <span className="flex min-w-0 items-center gap-2">
                        <Folder
                          className={`h-4 w-4 shrink-0 ${
                            active ? 'text-indigo-400' : 'text-slate-500'
                          }`}
                        />
                        <span className="truncate">{folder.name}</span>
                      </span>
                      <span className="shrink-0 rounded-full bg-slate-800 px-2 py-0.5 font-mono text-[11px] text-slate-300">
                        {folder.documentCount}
                      </span>
                    </button>
                    <button
                      type="button"
                      onClick={() => void handleDeleteFolder(folder)}
                      aria-label={`Delete folder ${folder.name}`}
                      className="rounded-lg p-1.5 text-slate-500 opacity-0 transition hover:bg-slate-800 hover:text-rose-300 group-hover:opacity-100 focus:opacity-100"
                    >
                      <Trash2 className="h-3.5 w-3.5" />
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      </aside>

      {/* Main Document Grid */}
      <section className="min-w-0 flex-1 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-slate-800 bg-slate-900/75 px-5 py-4">
          <div>
            <h1 className="text-lg font-bold tracking-tight text-white">
              {selectedFolder ? selectedFolder.name : 'Document Workspace'}
            </h1>
            <p className="text-xs text-slate-400">
              {selectedFolder
                ? `${documents.length} documents • Created by @${selectedFolder.createdByUsername}`
                : 'Select or create a virtual folder to inspect OCR & ML classifications'}
            </p>
          </div>

          <button
            type="button"
            disabled={!selectedFolder}
            onClick={() => setUploadOpen(true)}
            className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 px-4 py-2 text-xs font-semibold text-white shadow-lg shadow-indigo-600/20 transition hover:bg-indigo-500 disabled:cursor-not-allowed disabled:opacity-40"
          >
            <Upload className="h-4 w-4" />
            <span>Upload Documents</span>
          </button>
        </div>

        {/* Search & Filter */}
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="relative min-w-[220px] flex-1 sm:max-w-sm">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-500" />
            <input
              type="text"
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              placeholder="Filter by filename..."
              className="w-full rounded-xl border border-slate-800 bg-slate-900/80 py-2 pl-9 pr-3 text-xs text-slate-100 outline-none focus:border-indigo-500"
            />
          </div>

          <div className="flex flex-wrap items-center gap-1.5">
            {(['ALL', 'IdCard', 'Document', 'Form', 'Unknown'] as const).map((cat) => (
              <button
                key={cat}
                type="button"
                onClick={() => setCategoryFilter(cat)}
                className={`rounded-lg border px-2.5 py-1.5 text-xs font-medium transition ${
                  categoryFilter === cat
                    ? 'border-indigo-500/50 bg-indigo-500/15 text-indigo-200'
                    : 'border-slate-800 bg-slate-900 text-slate-400 hover:text-slate-200'
                }`}
              >
                {cat === 'ALL' ? 'All Types' : cat}
              </button>
            ))}
          </div>
        </div>

        {error && (
          <div className="rounded-xl border border-rose-500/40 bg-rose-500/10 px-4 py-3 text-xs text-rose-200">
            {error}
          </div>
        )}

        {loadingDocs ? (
          <div className="flex items-center justify-center rounded-2xl border border-slate-800 bg-slate-900/50 py-16 text-sm text-slate-400">
            <Loader2 className="mr-2 h-5 w-5 animate-spin text-indigo-400" />
            Loading documents...
          </div>
        ) : !selectedFolder ? (
          <div className="rounded-2xl border border-dashed border-slate-800 bg-slate-900/40 p-12 text-center text-sm text-slate-400">
            Create or choose a folder from the left sidebar to get started.
          </div>
        ) : filteredDocuments.length === 0 ? (
          <div className="rounded-2xl border border-dashed border-slate-800 bg-slate-900/40 p-12 text-center">
            <FileText className="mx-auto mb-3 h-8 w-8 text-slate-600" />
            <p className="text-sm font-medium text-slate-300">No documents match this view</p>
            <p className="mt-1 text-xs text-slate-500">
              Upload PNG, JPG, WEBP, TIFF, or PDF files to run OCR, face detection, and ML
              classification.
            </p>
          </div>
        ) : (
          <div className="grid grid-cols-1 gap-3.5 md:grid-cols-2 xl:grid-cols-3">
            {filteredDocuments.map((doc) => (
              <div
                key={doc.id}
                className="flex flex-col justify-between rounded-2xl border border-slate-800 bg-slate-900/75 p-4 transition hover:border-slate-700"
              >
                <div>
                  <div className="flex items-start justify-between gap-2">
                    <Link
                      to={`/documents/${doc.id}`}
                      className="min-w-0 flex-1 truncate text-sm font-semibold text-white transition hover:text-indigo-300"
                      title={doc.originalFileName}
                    >
                      {doc.originalFileName}
                    </Link>
                    <StatusBadge status={doc.status} />
                  </div>

                  <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
                    <CategoryBadge category={doc.confirmedType ?? doc.predictedType} size="xs" />
                    <ConfidencePill confidence={doc.confidence} />
                    {doc.hasFace && (
                      <span className="inline-flex items-center gap-1 rounded-full border border-sky-500/40 bg-sky-500/15 px-2 py-0.5 text-[11px] font-medium text-sky-300">
                        <ScanFace className="h-3 w-3" />
                        Face
                      </span>
                    )}
                    {doc.isConfirmed && (
                      <span className="inline-flex items-center gap-1 rounded-full border border-emerald-500/40 bg-emerald-500/15 px-2 py-0.5 text-[11px] font-medium text-emerald-300">
                        <CheckCircle2 className="h-3 w-3" />
                        Verified
                      </span>
                    )}
                    {doc.lockedByUsername && (
                      <span className="inline-flex items-center gap-1 rounded-full border border-amber-500/40 bg-amber-500/15 px-2 py-0.5 text-[11px] font-medium text-amber-200">
                        <Lock className="h-3 w-3" />
                        {doc.lockedByUsername}
                      </span>
                    )}
                  </div>

                  <div className="mt-3 flex flex-wrap items-center gap-x-3 gap-y-1 text-[11px] text-slate-400">
                    <span>{doc.pageCount} {doc.pageCount === 1 ? 'page' : 'pages'}</span>
                    <span>&bull;</span>
                    <span>{formatBytes(doc.fileSizeBytes)}</span>
                    <span>&bull;</span>
                    <span>@{doc.uploadedByUsername || 'system'}</span>
                  </div>
                </div>

                <div className="mt-4 flex items-center justify-between gap-2 border-t border-slate-800/80 pt-3">
                  <Link
                    to={`/documents/${doc.id}`}
                    className="inline-flex flex-1 items-center justify-center rounded-lg bg-slate-800 px-3 py-1.5 text-xs font-semibold text-slate-100 transition hover:bg-indigo-600 hover:text-white"
                  >
                    Open in Studio
                  </Link>
                  <button
                    type="button"
                    onClick={() => void handleDeleteDocument(doc)}
                    aria-label={`Delete ${doc.originalFileName}`}
                    className="rounded-lg border border-slate-800 bg-slate-950 p-1.5 text-slate-400 transition hover:border-rose-500/40 hover:text-rose-300"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>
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
