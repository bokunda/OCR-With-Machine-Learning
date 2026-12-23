interface ExtractedFieldsPanelProps {
  extractedFields: Record<string, unknown>;
}

function formatFieldLabel(key: string): string {
  const words = key
    .replace(/_/g, ' ')
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isKeyValue(value: unknown): value is { key: string; value: string } {
  return isPlainObject(value) && 'key' in value && 'value' in value;
}

function FieldValue({ value }: { value: unknown }) {
  if (value === null || value === undefined || value === '' || (Array.isArray(value) && value.length === 0)) {
    return <span className="text-soft">Not found</span>;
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
            <span className="text-soft">{key}:</span> {String(item ?? 'Not found')}
          </li>
        ))}
      </ul>
    );
  }
  return <span className="font-mono text-base break-words">{String(value)}</span>;
}

export function ExtractedFieldsPanel({ extractedFields }: ExtractedFieldsPanelProps) {
  const entries = Object.entries(extractedFields ?? {});

  if (entries.length === 0) {
    return <p className="px-6 py-10 text-soft">No fields were found in this document.</p>;
  }

  return (
    <dl>
      {entries.map(([key, value]) => (
        <div
          key={key}
          className="grid gap-x-4 border-b border-rule px-4 py-3 sm:grid-cols-[11rem_1fr] sm:px-6"
        >
          <dt className="font-semibold text-soft">{formatFieldLabel(key)}</dt>
          <dd className="min-w-0">
            <FieldValue value={value} />
          </dd>
        </div>
      ))}
    </dl>
  );
}
