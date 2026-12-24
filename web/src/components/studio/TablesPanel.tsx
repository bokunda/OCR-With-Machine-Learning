import { useT } from '../../i18n';
import type { DocumentPageDto } from '../../types/api';

interface TablesPanelProps {
  pages: DocumentPageDto[];
  editedTexts: Record<string, string>;
  currentPage: number;
  /** Points out a cell's line on the scan; null when the pointer leaves. */
  onHoverLine: (lineIndex: number | null) => void;
  onSelectLine: (page: number, lineIndex: number) => void;
  onDownload: () => void;
}

export function TablesPanel({
  pages,
  editedTexts,
  currentPage,
  onHoverLine,
  onSelectLine,
  onDownload,
}: TablesPanelProps) {
  const t = useT();
  const tables = pages.flatMap((page) => page.tables.map((table) => ({ page, table })));

  return (
    <div className="px-4 py-5 sm:px-6">
      <div className="flex flex-wrap items-center justify-between gap-x-6 gap-y-3">
        <p className="max-w-[44ch] text-soft">{t.tables.hint}</p>
        <button type="button" onClick={onDownload} className="btn">
          {t.tables.download}
        </button>
      </div>

      {tables.map(({ page, table }, tableIndex) => {
        const texts = new Map(page.lines.map((line) => [line.lineIndex, editedTexts[line.id] ?? line.text]));
        const isShown = page.pageNumber === currentPage;
        return (
          <section key={tableIndex} className="mt-7">
            <h3 className="heading text-2xl">{t.tables.title(tableIndex + 1, page.pageNumber)}</h3>
            <div className="mt-2 overflow-x-auto border-2 border-ink">
              <table className="w-full border-collapse text-sm">
                <tbody>
                  {table.rows.map((row, rowIndex) => (
                    <tr key={rowIndex} className="border-b border-rule last:border-b-0">
                      {row.map((cell, column) => (
                        <td
                          key={column}
                          className="border-r border-rule p-0 align-top font-mono last:border-r-0"
                          onMouseEnter={() => isShown && cell.length > 0 && onHoverLine(cell[0])}
                          onMouseLeave={() => onHoverLine(null)}
                        >
                          {cell.length > 0 && (
                            <button
                              type="button"
                              className="block w-full min-w-16 px-2 py-1.5 text-left hover:bg-marker"
                              onClick={() => onSelectLine(page.pageNumber, cell[0])}
                            >
                              {cell.map((index) => texts.get(index) ?? '').join(' ')}
                            </button>
                          )}
                        </td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        );
      })}
    </div>
  );
}
