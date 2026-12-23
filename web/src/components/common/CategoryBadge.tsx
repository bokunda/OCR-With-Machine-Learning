import type { DocumentCategory } from '../../types/api';

const CATEGORY_LABELS: Record<DocumentCategory, string> = {
  IdCard: 'ID card',
  Document: 'Document',
  Form: 'Form',
  Unknown: 'Unknown',
};

export function categoryLabel(category: string): string {
  return CATEGORY_LABELS[category as DocumentCategory] ?? category;
}

export function confidenceColor(confidence: number): string {
  if (confidence >= 0.85) return 'var(--color-good)';
  if (confidence >= 0.6) return 'var(--color-fair)';
  return 'var(--color-poor)';
}

/** Percentage with a short bar beneath it, so weak readings stand out when scanning a column. */
export function Confidence({ value }: { value: number }) {
  const color = confidenceColor(value);
  return (
    <span className="inline-block w-14 font-mono text-xs tabular-nums" style={{ color }}>
      {(value * 100).toFixed(1)}%
      <span className="mt-1 block h-[3px] bg-rule/50">
        <span
          className="block h-full"
          style={{ width: `${Math.max(0, Math.min(1, value)) * 100}%`, background: color }}
        />
      </span>
    </span>
  );
}
