import { useRef, useState, type DragEvent } from 'react';
import { Link } from 'react-router-dom';
import { Camera, Loader2, X } from 'lucide-react';
import { apiClient, ApiError } from '../../api/client';
import { loadPhoto } from '../../capture/photo';
import { PhotoCropper } from '../../capture/PhotoCropper';
import type { DocumentDetailDto, DuplicateDocumentDto, LanguageHint } from '../../types/api';
import { errorText, useT } from '../../i18n';

interface UploadModalProps {
  open: boolean;
  folderId: string;
  folderName: string;
  onClose: () => void;
  onUploaded: (documents: DocumentDetailDto[], hadFailures: boolean) => void;
}

const LANGUAGE_HINTS: LanguageHint[] = ['auto', 'eng', 'srp_latn', 'srp', 'multilingual'];

export function UploadModal({ open, folderId, folderName, onClose, onUploaded }: UploadModalProps) {
  const t = useT();
  const [files, setFiles] = useState<File[]>([]);
  const [languageHint, setLanguageHint] = useState<LanguageHint>('auto');
  const [duplicates, setDuplicates] = useState<
    Array<{ file: File; existing: DuplicateDocumentDto }>
  >([]);
  const [dragging, setDragging] = useState(false);
  const [progress, setProgress] = useState<{ current: number; total: number } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [photo, setPhoto] = useState<HTMLCanvasElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const cameraInputRef = useRef<HTMLInputElement | null>(null);

  const uploading = progress !== null;

  if (!open) return null;

  const handleClose = () => {
    setPhoto(null);
    setFiles([]);
    setDuplicates([]);
    setError(null);
    onClose();
  };

  const appendFiles = (incoming: FileList | null) => {
    if (!incoming) return;
    const list = Array.from(incoming);
    setFiles((prev) => [...prev, ...list]);
    setError(null);
  };

  const handlePhotoTaken = async (file: File | undefined) => {
    if (!file) return;
    setError(null);
    try {
      setPhoto(await loadPhoto(file));
    } catch {
      setError(t.capture.unreadable);
    }
  };

  const handlePageReady = (page: Blob) => {
    // The time tells photos of one sitting apart.
    const time = new Date().toLocaleString('sv').replace(/:/g, '.');
    setFiles((prev) => [
      ...prev,
      new File([page], `${t.capture.fileName} ${time}.jpg`, { type: 'image/jpeg' }),
    ]);
    setPhoto(null);
  };

  const handleDrop = (e: DragEvent<HTMLElement>) => {
    e.preventDefault();
    setDragging(false);
    appendFiles(e.dataTransfer.files);
  };

  const upload = async (selected: File[], allowDuplicate: boolean) => {
    setError(null);
    // Files that wait for a decision or a retry stay in the window until this upload is about them.
    const waitingFiles = files.filter((file) => !selected.includes(file));
    const waitingDuplicates = duplicates.filter(({ file }) => !selected.includes(file));
    setDuplicates(waitingDuplicates);
    const created: DocumentDetailDto[] = [];
    const failed: File[] = [];
    const messages: string[] = [];
    const alreadyThere: typeof duplicates = [];

    // One request per file: a bad file cannot sink the others, and progress is visible.
    for (const [index, file] of selected.entries()) {
      setProgress({ current: index + 1, total: selected.length });
      try {
        created.push(
          ...(await apiClient.uploadDocuments(folderId, languageHint, [file], allowDuplicate)),
        );
      } catch (err) {
        if (err instanceof ApiError && err.duplicate) {
          alreadyThere.push({ file, existing: err.duplicate });
          continue;
        }
        failed.push(file);
        const reason = errorText(err, (m) => m.upload.failed);
        messages.push(reason.includes(file.name) ? reason : `${file.name}: ${reason}`);
      }
    }
    setProgress(null);

    if (created.length > 0) {
      onUploaded(created, failed.length > 0 || alreadyThere.length > 0);
    }
    const remainingFiles = [...waitingFiles, ...failed];
    const remainingDuplicates = [...waitingDuplicates, ...alreadyThere];
    if (remainingFiles.length > 0 || remainingDuplicates.length > 0) {
      setFiles(remainingFiles);
      setDuplicates(remainingDuplicates);
      setError(messages.join('\n') || null);
    } else {
      handleClose();
    }
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center overflow-y-auto bg-table/85 p-4"
      role="dialog"
      aria-modal="true"
      aria-labelledby="upload-modal-title"
      onKeyDown={(e) => e.key === 'Escape' && !uploading && handleClose()}
    >
      <div className="w-full max-w-2xl border-2 border-ink bg-sheet p-6 sm:p-8">
        <div className="flex items-start justify-between gap-4">
          <h2 id="upload-modal-title" className="heading text-5xl">
            {photo ? t.capture.title : t.upload.title(folderName)}
          </h2>
          <button
            type="button"
            onClick={handleClose}
            disabled={uploading}
            aria-label={t.common.close}
            className="p-1 hover:bg-marker disabled:opacity-40"
          >
            <X className="h-6 w-6" />
          </button>
        </div>

        {photo && (
          <PhotoCropper photo={photo} onDone={handlePageReady} onCancel={() => setPhoto(null)} />
        )}
        <div hidden={photo !== null}>
          {/* Only where there is a camera to point at paper: a phone or a tablet. */}
          <button
            type="button"
            disabled={uploading}
            onClick={() => cameraInputRef.current?.click()}
            className="btn btn-solid mt-6 hidden w-full justify-center py-4 text-xl pointer-coarse:inline-flex"
          >
            <Camera className="h-6 w-6" />
            {files.length > 0 ? t.capture.another : t.capture.take}
          </button>
          <button
            type="button"
            disabled={uploading}
            onDragOver={(e) => {
              e.preventDefault();
              setDragging(true);
            }}
            onDragLeave={() => setDragging(false)}
            onDrop={handleDrop}
            onClick={() => fileInputRef.current?.click()}
            className={`mt-6 w-full border-2 border-dashed border-ink px-6 py-10 text-left disabled:opacity-50 ${
              dragging ? 'bg-marker' : 'bg-paper hover:bg-marker/50'
            }`}
          >
            <span className="block text-xl font-bold">{t.upload.drop}</span>
            <span className="mt-1 block text-soft">{t.upload.limits}</span>
          </button>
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
          <input
            ref={cameraInputRef}
            type="file"
            accept="image/*"
            capture="environment"
            aria-label={t.capture.take}
            data-testid="camera-input"
            onChange={(e) => {
              void handlePhotoTaken(e.target.files?.[0]);
              e.target.value = '';
            }}
            className="hidden"
          />

          {files.length > 0 && (
            <ul className="mt-4 max-h-48 overflow-y-auto border-t border-rule">
              {files.map((file, idx) => (
                <li
                  key={`${file.name}-${idx}`}
                  className="flex items-center gap-4 border-b border-rule py-1.5"
                >
                  <span className="min-w-0 flex-1 truncate font-semibold">{file.name}</span>
                  <span className="font-mono text-xs text-soft">
                    {(file.size / 1024).toFixed(1)} KB
                  </span>
                  <button
                    type="button"
                    disabled={uploading}
                    onClick={() => setFiles((prev) => prev.filter((_, i) => i !== idx))}
                    aria-label={t.common.removeNamed(file.name)}
                    className="p-1.5 text-soft hover:text-poor disabled:opacity-40"
                  >
                    <X className="h-4 w-4" />
                  </button>
                </li>
              ))}
            </ul>
          )}

          {duplicates.length > 0 && (
            <div role="alert" className="notice mt-4 bg-paper">
              <p className="font-bold">{t.upload.alreadyHere(duplicates.length)}</p>
              <ul>
                {duplicates.map(({ file, existing }, idx) => (
                  <li key={`${file.name}-${idx}`} className="break-words">
                    {t.upload.existing(
                      file.name,
                      existing.folderName,
                      existing.fileName === file.name ? null : existing.fileName,
                    )}{' '}
                    <Link to={`/documents/${existing.documentId}`} className="link">
                      {t.upload.open}
                    </Link>
                  </li>
                ))}
              </ul>
              <button
                type="button"
                disabled={uploading}
                onClick={() =>
                  void upload(
                    duplicates.map((d) => d.file),
                    true,
                  )
                }
                className="btn mt-3"
              >
                {t.upload.anyway(duplicates.length)}
              </button>
            </div>
          )}

          {error && (
            <div role="alert" className="notice notice-error mt-4">
              {error}
            </div>
          )}

          <div className="mt-6 flex flex-wrap items-end justify-between gap-5">
            <div className="w-64">
              <label
                htmlFor="upload-language-hint"
                className="block text-sm font-semibold text-soft"
              >
                {t.upload.language}
              </label>
              <select
                id="upload-language-hint"
                value={languageHint}
                disabled={uploading}
                onChange={(e) => setLanguageHint(e.target.value as LanguageHint)}
                className="field"
              >
                {LANGUAGE_HINTS.map((hint) => (
                  <option key={hint} value={hint}>
                    {t.upload.languages[hint]}
                  </option>
                ))}
              </select>
            </div>
            <button
              type="button"
              onClick={() => void upload(files, false)}
              disabled={uploading || files.length === 0}
              className="btn btn-solid text-lg"
            >
              {uploading ? (
                <>
                  <Loader2 className="h-4 w-4 animate-spin" />
                  {t.upload.uploading(progress.current, progress.total)}
                </>
              ) : (
                t.upload.submit(files.length)
              )}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
