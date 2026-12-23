import { useT, type Messages } from '../../i18n';
import type { DocumentCodeDto } from '../../types/api';

/** Only ordinary web addresses become links; a code can hold anything. */
function webAddress(text: string): URL | null {
  try {
    const url = new URL(text.trim());
    return url.protocol === 'https:' || url.protocol === 'http:' ? url : null;
  } catch {
    return null;
  }
}

function fieldValue(t: Messages, code: DocumentCodeDto, name: string): string {
  const value = code.fields[name];
  switch (name) {
    case 'amount':
      return `${Number(value).toLocaleString(t.locale, { minimumFractionDigits: 2 })} ${code.fields.currency ?? ''}`.trim();
    case 'issued_at':
      return new Date(value).toLocaleString(t.locale);
    case 'receipt_type':
    case 'transaction':
      return t.codes.values[value] ?? value;
    default:
      return value;
  }
}

export function CodesPanel({ codes }: { codes: DocumentCodeDto[] }) {
  const t = useT();
  return (
    <ul>
      {codes.map((code, idx) => {
        const link = code.kind === 'link' || code.kind === 'fiscal_receipt' ? webAddress(code.text) : null;
        return (
          <li key={idx} className="border-b-2 border-ink px-4 py-5 sm:px-6">
            <h3 className="heading text-3xl">{t.codes.kinds[code.kind] ?? code.kind}</h3>
            <p className="text-sm text-soft">{t.codes.where(code.format, code.pageNumber)}</p>

            {Object.keys(code.fields).length > 0 && (
              <dl className="mt-3 border-t border-rule">
                {Object.keys(t.codes.fields)
                  .filter((name) => name in code.fields)
                  .map((name) => (
                    <div key={name} className="grid gap-x-4 border-b border-rule py-2 sm:grid-cols-[9rem_1fr]">
                      <dt className="font-semibold text-soft">{t.codes.fields[name]}</dt>
                      <dd className="min-w-0 break-words">
                        {fieldValue(t, code, name)}
                        {code.problems.includes(name) && (
                          <strong className="block text-sm text-poor">{t.codes.problem}</strong>
                        )}
                      </dd>
                    </div>
                  ))}
              </dl>
            )}

            {link && (
              <a href={link.href} target="_blank" rel="noopener noreferrer" className="btn mt-4">
                {code.kind === 'fiscal_receipt' ? t.codes.verify : t.codes.openLink(link.host)}
              </a>
            )}

            <details className="mt-3 text-sm" open={code.kind === 'text'}>
              <summary className="cursor-pointer text-soft">{t.codes.content}</summary>
              <p className="mt-1 font-mono break-all whitespace-pre-wrap">{code.text}</p>
            </details>
          </li>
        );
      })}
    </ul>
  );
}
