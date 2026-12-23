/** "Glyph" sits in an OCR box; "Ledger" is closed with an accountant's double rule. */
export function Wordmark({ className = 'text-3xl' }: { className?: string }) {
  return (
    <span className={`heading inline-flex items-stretch ${className}`}>
      <span className="border-2 border-ink bg-marker px-[0.16em] pt-[0.1em] pb-[0.08em]">Glyph</span>
      <span className="double-rule ml-[0.08em] pt-[0.1em]">Ledger</span>
    </span>
  );
}
