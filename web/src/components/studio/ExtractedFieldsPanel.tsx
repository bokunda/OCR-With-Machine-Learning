import { Braces } from 'lucide-react';

interface ExtractedFieldsPanelProps {
  extractedFields: Record<string, unknown>;
}

function formatFieldLabel(key: string): string {
  return key
    .replace(/_/g, ' ')
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .replace(/\b\w/g, (ch) => ch.toUpperCase());
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function renderFieldValue(value: unknown) {
  if (value === null || value === undefined || value === '') {
    return <span className="italic text-slate-500">Not detected</span>;
  }

  if (Array.isArray(value)) {
    if (value.length === 0) {
      return <span className="italic text-slate-500">None</span>;
    }

    return (
      <div className="flex flex-wrap gap-1.5">
        {value.map((item, idx) => (
          <span
            key={idx}
            className="rounded-md border border-slate-700 bg-slate-900 px-2 py-0.5 font-mono text-xs text-slate-200"
          >
            {isPlainObject(item) ? JSON.stringify(item) : String(item)}
          </span>
        ))}
      </div>
    );
  }

  if (isPlainObject(value)) {
    const nestedEntries = Object.entries(value);
    if (nestedEntries.length === 0) {
      return <span className="italic text-slate-500">Empty</span>;
    }

    return (
      <dl className="space-y-1.5">
        {nestedEntries.map(([subKey, subVal]) => (
          <div
            key={subKey}
            className="flex flex-wrap items-baseline justify-between gap-2 rounded bg-slate-900/70 px-2 py-1 text-xs"
          >
            <dt className="font-medium text-slate-400">{subKey}</dt>
            <dd className="font-mono text-slate-200">
              {subVal === null || subVal === undefined ? '—' : String(subVal)}
            </dd>
          </div>
        ))}
      </dl>
    );
  }

  return <span className="font-mono text-sm text-slate-100">{String(value)}</span>;
}

export function ExtractedFieldsPanel({ extractedFields }: ExtractedFieldsPanelProps) {
  const entries = Object.entries(extractedFields ?? {});

  if (entries.length === 0) {
    return (
      <div className="rounded-xl border border-dashed border-slate-800 bg-slate-950/40 p-6 text-center text-sm text-slate-400">
        No structured fields were extracted for this document.
      </div>
    );
  }

  return (
    <div className="grid grid-cols-1 gap-3">
      {entries.map(([key, value]) => (
        <div
          key={key}
          className="rounded-xl border border-slate-800 bg-slate-950/60 p-3.5 transition hover:border-slate-700"
        >
          <div className="mb-1.5 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wider text-indigo-300">
            <Braces className="h-3.5 w-3.5 text-indigo-400" />
            <span>{formatFieldLabel(key)}</span>
          </div>
          <div>{renderFieldValue(value)}</div>
        </div>
      ))}
    </div>
  );
}
