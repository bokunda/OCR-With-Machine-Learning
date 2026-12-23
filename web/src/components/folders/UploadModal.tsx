import { useRef, useState, type DragEvent } from 'react';
import { FileUp, Loader2, Trash2, UploadCloud, X } from 'lucide-react';
import { apiClient, ApiError } from '../../api/client';
import type { DocumentDetailDto, LanguageHint } from '../../types/api';

interface UploadModalProps {
  open: boolean;
  folderId: string;
  folderName: string;
  onClose: () => void;
  onUploaded: (documents: DocumentDetailDto[], hadFailures: boolean) => void;
}

const LANGUAGE_OPTIONS: Array<{ value: LanguageHint; label: string }> = [
  { value: 'auto', label: 'Auto Detect (Recommended)' },
  { value: 'eng', label: 'English (eng)' },
  { value: 'srp_latn', label: 'Serbian Latin (srp_latn)' },
  { value: 'srp', label: 'Serbian Cyrillic (srp)' },
  { value: 'multilingual', label: 'Multilingual (eng + srp)' },
];

export function UploadModal({
  open,
  folderId,
  folderName,
  onClose,
  onUploaded,
}: UploadModalProps) {
  const [files, setFiles] = useState<File[]>([]);
  const [languageHint, setLanguageHint] = useState<LanguageHint>('auto');
  const [dragging, setDragging] = useState(false);
  const [progress, setProgress] = useState<{ current: number; total: number } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);

  const uploading = progress !== null;

  if (!open) return null;

  const handleClose = () => {
    setFiles([]);
    setError(null);
    onClose();
  };

  const appendFiles = (incoming: FileList | null) => {
    if (!incoming) return;
    const list = Array.from(incoming);
    setFiles((prev) => [...prev, ...list]);
    setError(null);
  };

  const handleDrop = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setDragging(false);
    appendFiles(e.dataTransfer.files);
  };

  const handleSubmit = async () => {
    if (files.length === 0) {
      setError('Select at least one image or PDF file to analyze.');
      return;
    }

    setError(null);
    const created: DocumentDetailDto[] = [];
    const failed: File[] = [];
    const messages: string[] = [];

    // One request per file: a bad file cannot sink the others, and OCR time stays per-request.
    for (const [index, file] of files.entries()) {
      setProgress({ current: index + 1, total: files.length });
      try {
        created.push(...(await apiClient.uploadDocuments(folderId, languageHint, [file])));
      } catch (err) {
        failed.push(file);
        const reason =
          err instanceof ApiError ? err.message : 'Upload failed. Check your connection and retry.';
        messages.push(reason.includes(file.name) ? reason : `${file.name}: ${reason}`);
      }
    }
    setProgress(null);

    if (created.length > 0) {
      onUploaded(created, failed.length > 0);
    }
    if (failed.length > 0) {
      setFiles(failed);
      setError(messages.join('\n'));
    } else {
      handleClose();
    }
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/80 p-4 backdrop-blur-sm"
      role="dialog"
      aria-modal="true"
      aria-labelledby="upload-modal-title"
    >
      <div className="w-full max-w-xl rounded-2xl border border-slate-800 bg-slate-900 shadow-2xl">
        <div className="flex items-center justify-between border-b border-slate-800 px-5 py-4">
          <div>
            <h2 id="upload-modal-title" className="text-base font-semibold text-white">
              Upload &amp; Analyze Documents
            </h2>
            <p className="text-xs text-slate-400">
              Destination folder: <span className="font-medium text-indigo-300">{folderName}</span>
            </p>
          </div>
          <button
            type="button"
            onClick={handleClose}
            disabled={uploading}
            aria-label="Close upload modal"
            className="rounded-lg p-1.5 text-slate-400 transition hover:bg-slate-800 hover:text-white disabled:opacity-40"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="space-y-4 p-5">
          {/* Language Hint */}
          <div>
            <label
              htmlFor="upload-language-hint"
              className="mb-1.5 block text-xs font-medium text-slate-300"
            >
              OCR Language Hint
            </label>
            <select
              id="upload-language-hint"
              value={languageHint}
              disabled={uploading}
              onChange={(e) => setLanguageHint(e.target.value as LanguageHint)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 outline-none focus:border-indigo-500"
            >
              {LANGUAGE_OPTIONS.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </div>

          {/* Dropzone */}
          <div
            onDragOver={(e) => {
              e.preventDefault();
              setDragging(true);
            }}
            onDragLeave={() => setDragging(false)}
            onDrop={handleDrop}
            onClick={() => fileInputRef.current?.click()}
            className={`flex cursor-pointer flex-col items-center justify-center rounded-xl border-2 border-dashed p-8 text-center transition ${
              dragging
                ? 'border-indigo-400 bg-indigo-500/10'
                : 'border-slate-700 bg-slate-950/50 hover:border-slate-600 hover:bg-slate-950/80'
            }`}
          >
            <UploadCloud className="mb-2 h-8 w-8 text-indigo-400" />
            <p className="text-sm font-medium text-slate-200">
              Drag &amp; drop images or PDFs here, or click to browse
            </p>
            <p className="mt-1 text-xs text-slate-400">
              PNG, JPG, WEBP, TIFF or PDF, up to 20 MB each. The first 10 pages of a PDF are analyzed.
            </p>
            <input
              ref={fileInputRef}
              type="file"
              multiple
              accept=".png,.jpg,.jpeg,.webp,.tif,.tiff,.pdf"
              onChange={(e) => {
                appendFiles(e.target.files);
                e.target.value = ''; // Allow re-selecting the same file after removing it
              }}
              className="hidden"
            />
          </div>

          {/* Selected files list */}
          {files.length > 0 && (
            <div className="max-h-40 space-y-1.5 overflow-y-auto rounded-xl border border-slate-800 bg-slate-950/60 p-2.5">
              {files.map((file, idx) => (
                <div
                  key={`${file.name}-${idx}`}
                  className="flex items-center justify-between gap-2 rounded-lg bg-slate-900 px-3 py-1.5 text-xs"
                >
                  <div className="flex min-w-0 items-center gap-2">
                    <FileUp className="h-3.5 w-3.5 shrink-0 text-indigo-400" />
                    <span className="truncate font-medium text-slate-200">{file.name}</span>
                    <span className="shrink-0 font-mono text-[11px] text-slate-400">
                      {(file.size / 1024).toFixed(1)} KB
                    </span>
                  </div>
                  <button
                    type="button"
                    disabled={uploading}
                    onClick={() => setFiles((prev) => prev.filter((_, i) => i !== idx))}
                    aria-label={`Remove ${file.name}`}
                    className="rounded p-1 text-slate-400 hover:bg-slate-800 hover:text-rose-300"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              ))}
            </div>
          )}

          {error && (
            <div className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 text-xs whitespace-pre-line text-rose-200">
              {error}
            </div>
          )}
        </div>

        <div className="flex items-center justify-end gap-2 border-t border-slate-800 px-5 py-3.5">
          <button
            type="button"
            onClick={handleClose}
            disabled={uploading}
            className="rounded-lg border border-slate-700 bg-slate-800 px-3.5 py-2 text-xs font-medium text-slate-200 transition hover:bg-slate-700 disabled:opacity-50"
          >
            Cancel
          </button>
          <button
            type="button"
            onClick={() => void handleSubmit()}
            disabled={uploading || files.length === 0}
            className="inline-flex items-center gap-2 rounded-lg bg-indigo-600 px-4 py-2 text-xs font-semibold text-white transition hover:bg-indigo-500 disabled:cursor-not-allowed disabled:opacity-50"
          >
            {uploading ? (
              <>
                <Loader2 className="h-3.5 w-3.5 animate-spin" />
                <span>
                  Analyzing {progress.current} of {progress.total}...
                </span>
              </>
            ) : (
              <span>Upload &amp; Run Pipeline ({files.length})</span>
            )}
          </button>
        </div>
      </div>
    </div>
  );
}
