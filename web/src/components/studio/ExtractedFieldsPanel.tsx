import { useState, type FormEvent } from 'react';
import { useT, type Messages } from '../../i18n';
import type { CustomFieldValueDto } from '../../types/api';

interface ExtractedFieldsPanelProps {
  /** The folder's own fields, shown first. */
  customFields: CustomFieldValueDto[];
  extractedFields: Record<string, unknown>;
  correctedFields: string[];
  disabled: boolean;
  /** Saves a new value, or goes back to the extracted one when given null. Resolves to false on failure. */
  onSaveField: (name: string, value: string | null) => Promise<boolean>;
}

function formatFieldLabel(t: Messages, key: string): string {
  if (t.fields.names[key]) return t.fields.names[key];
  const words = key
    .replace(/_/g, ' ')
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** Dates and amounts are stored as 2026-02-03 and 120000.00; people read them the way their language writes them. */
function readable(t: Messages, name: string, value: unknown): unknown {
  if (typeof value !== 'string') return value;
  if (name.endsWith('_amount') && /^-?\d+\.\d{2}$/.test(value)) {
    return Number(value).toLocaleString(t.locale, { minimumFractionDigits: 2 });
  }
  if (name.endsWith('_date') && /^\d{4}-\d{2}-\d{2}$/.test(value)) {
    return new Date(`${value}T12:00:00`).toLocaleDateString(t.locale);
  }
  return value;
}

function readableCustom(t: Messages, { type, value }: CustomFieldValueDto): unknown {
  if (value && type === 'Number' && /^-?\d+\.\d+$/.test(value)) {
    return Number(value).toLocaleString(t.locale, { minimumFractionDigits: value.split('.')[1].length });
  }
  return type === 'Date' ? readable(t, '_date', value) : value;
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isKeyValue(value: unknown): value is { key: string; value: string } {
  return isPlainObject(value) && 'key' in value && 'value' in value;
}

function FieldValue({ value }: { value: unknown }) {
  const t = useT();
  if (value === null || value === undefined || value === '' || (Array.isArray(value) && value.length === 0)) {
    return <span className="text-soft">{t.fields.notFound}</span>;
  }
  if (Array.isArray(value)) {
    return (
      <ul>
        {value.map((item, idx) => (
          <li key={idx} className="font-mono text-sm leading-7 break-words">
            {isKeyValue(item) ? (
              <>
                <span className="text-soft">{item.key}:</span> {item.value}
              </>
            ) : isPlainObject(item) ? (
              JSON.stringify(item)
            ) : (
              String(item)
            )}
          </li>
        ))}
      </ul>
    );
  }
  if (isPlainObject(value)) {
    return (
      <ul>
        {Object.entries(value).map(([key, item]) => (
          <li key={key} className="font-mono text-sm leading-7 break-words">
            <span className="text-soft">{key}:</span> {String(item ?? t.fields.notFound)}
          </li>
        ))}
      </ul>
    );
  }
  return <span className="font-mono text-base break-words">{String(value)}</span>;
}

export function ExtractedFieldsPanel({
  customFields,
  extractedFields,
  correctedFields,
  disabled,
  onSaveField,
}: ExtractedFieldsPanelProps) {
  const t = useT();
  const [editing, setEditing] = useState<{ name: string; value: string } | null>(null);
  const [saving, setSaving] = useState(false);
  const entries = [
    ...customFields.map((field) => ({
      key: `custom:${field.id}`,
      label: field.name,
      value: field.value as unknown,
      shown: readableCustom(t, field),
      isCorrected: field.isCorrected,
    })),
    ...Object.entries(extractedFields ?? {}).map(([key, value]) => ({
      key,
      label: formatFieldLabel(t, key),
      value,
      shown: readable(t, key, value),
      isCorrected: correctedFields.includes(key),
    })),
  ];

  const save = async (name: string, value: string | null) => {
    setSaving(true);
    if (await onSaveField(name, value)) {
      setEditing(null);
    }
    setSaving(false);
  };

  if (entries.length === 0) {
    return <p className="px-6 py-10 text-soft">{t.fields.none}</p>;
  }

  return (
    <dl>
      {entries.map(({ key, label, value, shown, isCorrected }) => {
        // Lists and groups follow the text; only single values can be corrected here.
        const isEditable = value === null || typeof value === 'string';
        return (
          <div
            key={key}
            className="grid gap-x-4 border-b border-rule px-4 py-3 sm:grid-cols-[11rem_1fr] sm:px-6"
          >
            <dt className="font-semibold text-soft">{label}</dt>
            <dd className="min-w-0">
              {editing?.name === key ? (
                <form
                  onSubmit={(e: FormEvent) => {
                    e.preventDefault();
                    void save(key, editing.value);
                  }}
                  className="flex flex-wrap items-center gap-x-4 gap-y-2"
                >
                  <input
                    type="text"
                    aria-label={label}
                    autoFocus
                    maxLength={500}
                    value={editing.value}
                    readOnly={saving}
                    onChange={(e) => setEditing({ name: key, value: e.target.value })}
                    onKeyDown={(e) => e.key === 'Escape' && setEditing(null)}
                    className="field min-w-40 flex-1 font-mono text-base"
                  />
                  <button type="submit" disabled={saving || disabled} className="link">
                    {saving ? t.common.saving : t.common.save}
                  </button>
                  <button type="button" onClick={() => setEditing(null)} className="link text-soft">
                    {t.common.cancel}
                  </button>
                </form>
              ) : (
                <div className="flex items-baseline justify-between gap-4">
                  <div className="min-w-0">
                    <FieldValue value={shown} />
                    {isCorrected && (
                      <p className="text-sm text-soft">
                        {t.fields.corrected}{' '}
                        <button
                          type="button"
                          disabled={disabled || saving}
                          onClick={() => void save(key, null)}
                          className="link"
                        >
                          {t.fields.undo}
                        </button>
                      </p>
                    )}
                  </div>
                  {isEditable && (
                    <button
                      type="button"
                      disabled={disabled}
                      aria-label={t.fields.editNamed(label)}
                      onClick={() => setEditing({ name: key, value: value ?? '' })}
                      className="link text-soft"
                    >
                      {t.common.edit}
                    </button>
                  )}
                </div>
              )}
            </dd>
          </div>
        );
      })}
    </dl>
  );
}
