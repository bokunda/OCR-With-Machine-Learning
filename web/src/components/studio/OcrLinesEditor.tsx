import { Lock } from 'lucide-react';
import { Confidence, REVIEW_THRESHOLD } from '../common/CategoryBadge';
import type { OcrLineItemDto } from '../../types/api';
import { useT } from '../../i18n';

interface OcrLinesEditorProps {
  lines: OcrLineItemDto[];
  editedTexts: Record<string, string>;
  onChangeLine: (id: string, text: string) => void;
  hoveredLineIndex: number | null;
  onHoverLine: (lineIndex: number | null) => void;
  onFocusLine?: (lineIndex: number | null) => void;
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
  onFocusLine,
  disabled,
  lockedByOtherUsername,
  onSave,
  saving = false,
  hasUnsavedChanges = false,
}: OcrLinesEditorProps) {
  const t = useT();
  return (
    <div>
      {lockedByOtherUsername && (
        <p className="notice border-fair">
          <Lock className="mr-1.5 mb-0.5 inline h-4 w-4" />
          <strong>{t.lines.locked(lockedByOtherUsername)}</strong>
          {t.lines.lockedHint}
        </p>
      )}

      <div className="sticky top-0 z-10 flex items-center justify-between gap-4 border-b border-rule bg-sheet px-4 py-2.5 sm:px-6">
        <p className="text-sm text-soft">
          {hasUnsavedChanges ? t.lines.unsaved : t.lines.clickToCorrect}
        </p>
        {onSave && (
          <button
            type="button"
            onClick={onSave}
            disabled={disabled || saving}
            className={hasUnsavedChanges ? 'btn btn-solid' : 'btn'}
          >
            {saving ? t.common.saving : t.lines.save}
          </button>
        )}
      </div>

      {lines.length === 0 ? (
        <p className="px-6 py-10 text-soft">{t.lines.none}</p>
      ) : (
        <ol>
          {lines.map((line) => {
            const isHighlighted = hoveredLineIndex === line.lineIndex;
            const wasCorrected = line.text !== line.originalText;
            return (
              <li
                key={line.id}
                data-testid={`ocr-line-row-${line.lineIndex}`}
                data-highlighted={isHighlighted ? 'true' : 'false'}
                onMouseEnter={() => onHoverLine(line.lineIndex)}
                onMouseLeave={() => onHoverLine(null)}
                className={`flex items-center border-b border-rule pr-3 sm:pr-5 ${isHighlighted ? 'bg-marker' : ''}`}
              >
                <span className="w-12 shrink-0 pr-3 text-right font-mono text-xs text-soft">
                  {line.lineIndex + 1}
                </span>
                <div className="flex min-w-0 flex-1 flex-col self-stretch border-l-[6px] border-double border-margin">
                  <input
                    id={`ocr-line-${line.lineIndex}`}
                    type="text"
                    aria-label={t.lines.line(line.lineIndex + 1)}
                    value={editedTexts[line.id] ?? line.text}
                    disabled={disabled}
                    onChange={(e) => onChangeLine(line.id, e.target.value)}
                    onFocus={() => onFocusLine?.(line.lineIndex)}
                    onBlur={() => onFocusLine?.(null)}
                    className="w-full flex-1 bg-transparent px-4 py-2.5 font-mono text-sm outline-none disabled:cursor-not-allowed disabled:text-soft"
                  />
                  {wasCorrected && (
                    <p className="px-4 pb-2 font-mono text-xs break-words text-soft">
                      {t.review.readAs} {line.originalText || t.lines.nothing}
                    </p>
                  )}
                </div>
                {line.isReviewed ? (
                  <span className="w-14 font-mono text-xs text-good">{t.review.checked}</span>
                ) : (
                  <Confidence value={line.confidence} good={REVIEW_THRESHOLD} />
                )}
              </li>
            );
          })}
        </ol>
      )}
    </div>
  );
}
