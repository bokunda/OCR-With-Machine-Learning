import { percent, useT, type Messages } from '../../i18n';
import type { DocumentCategory } from '../../types/api';

export function categoryLabel(t: Messages, category: string): string {
  return t.categories[category as DocumentCategory] ?? category;
}

/** Lines read with less than this wait for a person. Mirrors ReviewPolicy.ConfidenceThreshold. */
export const REVIEW_THRESHOLD = 0.95;

export function confidenceColor(confidence: number, good = 0.85): string {
  if (confidence >= good) return 'var(--color-good)';
  if (confidence >= 0.6) return 'var(--color-fair)';
  return 'var(--color-poor)';
}

/** Percentage with a short bar beneath it, so weak readings stand out when scanning a column. */
export function Confidence({ value, good }: { value: number; good?: number }) {
  const t = useT();
  const color = confidenceColor(value, good);
  return (
    <span className="inline-block w-14 font-mono text-xs tabular-nums" style={{ color }}>
      {percent(t, value)}
      <span className="mt-1 block h-[3px] bg-rule/50">
        <span
          className="block h-full"
          style={{ width: `${Math.max(0, Math.min(1, value)) * 100}%`, background: color }}
        />
      </span>
    </span>
  );
}
