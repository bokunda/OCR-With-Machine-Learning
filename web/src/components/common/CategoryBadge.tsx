import type { DocumentCategory, DocumentStatus } from '../../types/api';

const CATEGORY_STYLES: Record<DocumentCategory, string> = {
  IdCard: 'bg-indigo-500/15 text-indigo-300 border-indigo-500/40',
  Document: 'bg-sky-500/15 text-sky-300 border-sky-500/40',
  Form: 'bg-violet-500/15 text-violet-300 border-violet-500/40',
  Unknown: 'bg-slate-700/40 text-slate-300 border-slate-600/50',
};

const CATEGORY_LABELS: Record<DocumentCategory, string> = {
  IdCard: 'ID Card',
  Document: 'Document',
  Form: 'Form',
  Unknown: 'Unknown',
};

export function CategoryBadge({
  category,
  size = 'sm',
}: {
  category: DocumentCategory;
  size?: 'xs' | 'sm';
}) {
  const padding = size === 'xs' ? 'px-2 py-0.5 text-[11px]' : 'px-2.5 py-1 text-xs';
  return (
    <span
      className={`inline-flex items-center gap-1 rounded-full border font-medium tracking-wide ${padding} ${
        CATEGORY_STYLES[category] ?? CATEGORY_STYLES.Unknown
      }`}
    >
      {CATEGORY_LABELS[category] ?? category}
    </span>
  );
}

export function ConfidencePill({ confidence }: { confidence: number }) {
  const pct = Math.round(confidence * 1000) / 10;
  const color =
    confidence >= 0.85
      ? 'bg-emerald-500/15 text-emerald-300 border-emerald-500/35'
      : confidence >= 0.6
        ? 'bg-amber-500/15 text-amber-300 border-amber-500/35'
        : 'bg-rose-500/15 text-rose-300 border-rose-500/35';

  return (
    <span
      className={`inline-flex items-center rounded-full border px-2 py-0.5 font-mono text-[11px] font-medium ${color}`}
    >
      {pct.toFixed(1)}%
    </span>
  );
}

export function StatusBadge({ status }: { status: DocumentStatus }) {
  const styles: Record<DocumentStatus, string> = {
    Ready: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30',
    Processing: 'bg-amber-500/15 text-amber-300 border-amber-500/30',
    Pending: 'bg-slate-700/40 text-slate-300 border-slate-600/40',
    Failed: 'bg-rose-500/15 text-rose-300 border-rose-500/30',
  };

  return (
    <span
      className={`inline-flex items-center rounded-md border px-2 py-0.5 text-[11px] font-medium ${
        styles[status] ?? styles.Pending
      }`}
    >
      {status}
    </span>
  );
}
