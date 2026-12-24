import { useState } from 'react';
import { useT } from '../../i18n';

/** A secret that the server will not show again. */
export function ShownOnce({ label, value, onClose }: { label: string; value: string; onClose: () => void }) {
  const t = useT();
  const [copied, setCopied] = useState(false);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    } catch {
      // The value is on the page and can be selected by hand.
    }
  };

  return (
    <div role="status" className="notice mt-5">
      <p className="font-bold">{label}</p>
      <p className="mt-2 font-mono text-sm break-all select-all">{value}</p>
      <div className="mt-3 flex items-center gap-5">
        <button type="button" onClick={() => void copy()} className="btn">
          {copied ? t.integrations.copied : t.integrations.copy}
        </button>
        <button type="button" onClick={onClose} className="link text-soft">
          {t.integrations.saved}
        </button>
      </div>
    </div>
  );
}
