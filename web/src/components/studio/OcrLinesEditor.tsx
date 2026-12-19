import { Lock, Save } from 'lucide-react';
import { ConfidencePill } from '../common/CategoryBadge';
import type { OcrLineItemDto } from '../../types/api';

interface OcrLinesEditorProps {
  lines: OcrLineItemDto[];
  editedTexts: Record<string, string>;
  onChangeLine: (id: string, text: string) => void;
  hoveredLineIndex: number | null;
  onHoverLine: (lineIndex: number | null) => void;
  disabled: boolean;
  lockedByOtherUsername?: string | null;
  onSave?: () => void;
  saving?: boolean;
  hasUnsavedChanges?: boolean;
}

export function OcrLinesEditor({
  lines,
  editedTexts,
  onChangeLine,
  hoveredLineIndex,
  onHoverLine,
  disabled,
  lockedByOtherUsername,
  onSave,
  saving = false,
  hasUnsavedChanges = false,
}: OcrLinesEditorProps) {
  return (
    <div className="flex flex-col gap-3">
      {lockedByOtherUsername && (
        <div className="flex items-center gap-2 rounded-lg border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-200">
          <Lock className="h-4 w-4 shrink-0 text-amber-400" />
          <span>
            <strong className="font-semibold">{`Locked by ${lockedByOtherUsername}`}</strong>
            {' — line editing and saving are disabled until the lock is released.'}
          </span>
        </div>
      )}

      <div className="flex items-center justify-between gap-2">
        <p className="text-xs text-slate-400">
          {lines.length} {lines.length === 1 ? 'line' : 'lines'} on this page. Hover any row to
          highlight its bounding box.
        </p>
        {onSave && (
          <button
            type="button"
            onClick={onSave}
            disabled={disabled || saving}
            className="inline-flex items-center gap-1.5 rounded-lg bg-indigo-600 px-3 py-1.5 text-xs font-semibold text-white shadow-sm transition hover:bg-indigo-500 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <Save className="h-3.5 w-3.5" />
            <span>{saving ? 'Saving...' : hasUnsavedChanges ? 'Save Changes *' : 'Save Changes'}</span>
          </button>
        )}
      </div>

      {lines.length === 0 ? (
        <div className="rounded-xl border border-dashed border-slate-800 bg-slate-950/40 p-6 text-center text-sm text-slate-400">
          No OCR text lines detected on this page.
        </div>
      ) : (
        <div className="flex flex-col gap-2">
          {lines.map((line) => {
            const isHighlighted = hoveredLineIndex === line.lineIndex;
            const currentValue = editedTexts[line.id] ?? line.text;

            return (
              <div
                key={line.id}
                data-testid={`ocr-line-row-${line.lineIndex}`}
                data-highlighted={isHighlighted ? 'true' : 'false'}
                onMouseEnter={() => onHoverLine(line.lineIndex)}
                onMouseLeave={() => onHoverLine(null)}
                className={`flex items-center gap-2.5 rounded-lg border p-2 transition ${
                  isHighlighted
                    ? 'border-cyan-400/70 bg-cyan-500/10 ring-1 ring-cyan-400/40'
                    : 'border-slate-800 bg-slate-950/50 hover:border-slate-700'
                }`}
              >
                <span className="w-8 shrink-0 text-center font-mono text-[11px] font-medium text-slate-400">
                  L{line.lineIndex + 1}
                </span>

                <input
                  type="text"
                  aria-label={`OCR line ${line.lineIndex + 1}`}
                  value={currentValue}
                  disabled={disabled}
                  onChange={(e) => onChangeLine(line.id, e.target.value)}
                  onFocus={() => onHoverLine(line.lineIndex)}
                  onBlur={() => onHoverLine(null)}
                  className="min-w-0 flex-1 rounded-md border border-slate-800 bg-slate-900 px-2.5 py-1.5 font-mono text-xs text-slate-100 outline-none transition focus:border-indigo-500 focus:ring-1 focus:ring-indigo-500 disabled:cursor-not-allowed disabled:bg-slate-900/50 disabled:text-slate-400"
                />

                <div className="shrink-0">
                  <ConfidencePill confidence={line.confidence} />
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
