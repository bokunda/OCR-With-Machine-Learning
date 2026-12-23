import { useState, type MouseEvent as ReactMouseEvent } from 'react';
import { ChevronLeft, ChevronRight, Eye, EyeOff, Minus, Plus, RotateCw } from 'lucide-react';
import { buildProtectedImageUrl } from '../../api/client';
import { confidenceColor, REVIEW_THRESHOLD } from '../common/CategoryBadge';
import type { DocumentPageDto, OcrLineItemDto } from '../../types/api';

interface InteractivePageCanvasProps {
  page: DocumentPageDto | null;
  pageCount: number;
  currentPage: number;
  onPageChange: (pageNumber: number) => void;
  accessToken: string | null;
  hoveredLineIndex: number | null;
  onHoverLine: (lineIndex: number | null) => void;
  onSelectLine?: (lineIndex: number) => void;
  emptyMessage?: string;
}

function getBoxStrokeColor(line: OcrLineItemDto, isHighlighted: boolean): string {
  if (isHighlighted) return 'var(--color-ink)';
  return line.isReviewed ? 'var(--color-good)' : confidenceColor(line.confidence, REVIEW_THRESHOLD);
}

export function InteractivePageCanvas({
  page,
  pageCount,
  currentPage,
  onPageChange,
  accessToken,
  hoveredLineIndex,
  onHoverLine,
  onSelectLine,
  emptyMessage = 'This document has no page image.',
}: InteractivePageCanvasProps) {
  const [zoom, setZoom] = useState(1);
  const [rotation, setRotation] = useState(0);
  const [showBoxes, setShowBoxes] = useState(true);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [dragOrigin, setDragOrigin] = useState<{ x: number; y: number } | null>(null);

  const handleZoomIn = () => setZoom((z) => Math.min(3, Number((z + 0.25).toFixed(2))));
  const handleZoomOut = () => setZoom((z) => Math.max(0.5, Number((z - 0.25).toFixed(2))));
  const handleReset = () => {
    setZoom(1);
    setRotation(0);
    setPan({ x: 0, y: 0 });
  };
  const handleRotate = () => setRotation((r) => (r + 90) % 360);

  const handleMouseDown = (e: ReactMouseEvent<HTMLDivElement>) => {
    if ((e.target as HTMLElement).closest('rect')) return;
    setDragOrigin({ x: e.clientX - pan.x, y: e.clientY - pan.y });
  };

  const handleMouseMove = (e: ReactMouseEvent<HTMLDivElement>) => {
    if (!dragOrigin) return;
    setPan({
      x: e.clientX - dragOrigin.x,
      y: e.clientY - dragOrigin.y,
    });
  };

  const handleMouseUp = () => setDragOrigin(null);

  const protectedSrc = page ? buildProtectedImageUrl(page.imageUrl, accessToken) : '';

  return (
    <div className="flex h-full min-h-0 flex-col bg-table text-[#d8e8d2]">
      <div className="flex flex-wrap items-center justify-between border-b border-table-line px-2">
        <div className="flex items-center">
          <button type="button" onClick={handleZoomOut} aria-label="Zoom out" title="Zoom out" className="tool">
            <Minus className="h-4 w-4" />
          </button>
          <button
            type="button"
            onClick={handleReset}
            aria-label="Reset view"
            title="Reset view"
            className="tool w-14 font-mono text-xs"
          >
            {Math.round(zoom * 100)}%
          </button>
          <button type="button" onClick={handleZoomIn} aria-label="Zoom in" title="Zoom in" className="tool">
            <Plus className="h-4 w-4" />
          </button>
          <button type="button" onClick={handleRotate} aria-label="Rotate" title="Rotate" className="tool">
            <RotateCw className="h-4 w-4" />
          </button>
          <button
            type="button"
            onClick={() => setShowBoxes((v) => !v)}
            aria-label="Show boxes"
            title={showBoxes ? 'Hide boxes' : 'Show boxes'}
            aria-pressed={showBoxes}
            className="tool"
          >
            {showBoxes ? <Eye className="h-4 w-4" /> : <EyeOff className="h-4 w-4" />}
          </button>
        </div>

        <div className="flex items-center text-sm">
          <button
            type="button"
            onClick={() => onPageChange(Math.max(1, currentPage - 1))}
            disabled={currentPage <= 1}
            aria-label="Previous page"
            className="tool"
          >
            <ChevronLeft className="h-4 w-4" />
          </button>
          <span className="tabular-nums">
            Page {currentPage} of {Math.max(1, pageCount)}
          </span>
          <button
            type="button"
            onClick={() => onPageChange(Math.min(pageCount, currentPage + 1))}
            disabled={currentPage >= pageCount}
            aria-label="Next page"
            className="tool"
          >
            <ChevronRight className="h-4 w-4" />
          </button>
        </div>
      </div>

      {/* Pan and zoom stage */}
      <div
        onMouseDown={handleMouseDown}
        onMouseMove={handleMouseMove}
        onMouseUp={handleMouseUp}
        onMouseLeave={handleMouseUp}
        className={`relative flex min-h-[300px] flex-1 items-center justify-center overflow-hidden p-6 ${
          dragOrigin ? 'cursor-grabbing' : 'cursor-grab'
        }`}
      >
        {!page ? (
          <p>{emptyMessage}</p>
        ) : (
          <div
            className="relative inline-block max-w-full"
            style={{
              transform: `translate(${pan.x}px, ${pan.y}px) scale(${zoom}) rotate(${rotation}deg)`,
              transformOrigin: 'center center',
            }}
          >
            <img
              src={protectedSrc}
              alt={`Document page ${page.pageNumber}`}
              draggable={false}
              className="block max-h-[calc(100dvh-24rem)] w-auto max-w-full bg-white object-contain select-none"
            />

            {showBoxes && (
              <>
                <svg
                  viewBox="0 0 1000 1000"
                  preserveAspectRatio="none"
                  aria-label={`OCR bounding boxes for page ${page.pageNumber}`}
                  className="pointer-events-auto absolute inset-0 h-full w-full"
                >
                  {page.faceBoxes.map((face, idx) => {
                    const x = face.x1 * 1000;
                    const y = face.y1 * 1000;
                    const width = Math.max(4, (face.x2 - face.x1) * 1000);
                    const height = Math.max(4, (face.y2 - face.y1) * 1000);
                    return (
                      <rect
                        key={`face-${idx}`}
                        data-testid={`face-box-${idx}`}
                        x={x}
                        y={y}
                        width={width}
                        height={height}
                        fill="none"
                        stroke="var(--color-ink)"
                        strokeWidth={2.5}
                        strokeDasharray="7 5"
                        vectorEffect="non-scaling-stroke"
                      />
                    );
                  })}

                  {page.lines.map((line) => {
                    const isHighlighted = hoveredLineIndex === line.lineIndex;
                    const strokeColor = getBoxStrokeColor(line, isHighlighted);
                    const x = line.x1 * 1000;
                    const y = line.y1 * 1000;
                    const width = Math.max(4, (line.x2 - line.x1) * 1000);
                    const height = Math.max(4, (line.y2 - line.y1) * 1000);

                    return (
                      <rect
                        key={line.id}
                        data-testid={`ocr-box-${line.lineIndex}`}
                        data-line-index={line.lineIndex}
                        data-highlighted={isHighlighted ? 'true' : 'false'}
                        x={x}
                        y={y}
                        width={width}
                        height={height}
                        fill={isHighlighted ? 'var(--color-marker)' : 'transparent'}
                        fillOpacity={0.55}
                        stroke={strokeColor}
                        strokeWidth={isHighlighted ? 2.5 : 1.5}
                        vectorEffect="non-scaling-stroke"
                        className="cursor-pointer"
                        onMouseEnter={() => onHoverLine(line.lineIndex)}
                        onMouseLeave={() => onHoverLine(null)}
                        onClick={() => onSelectLine?.(line.lineIndex)}
                      />
                    );
                  })}
                </svg>

                {/* HTML rather than SVG text, which the stretched viewBox would distort. */}
                {page.faceBoxes.map((face, idx) => (
                  <div
                    key={`face-badge-${idx}`}
                    style={{
                      left: `${face.x1 * 100}%`,
                      top: `${Math.max(0, face.y1 * 100)}%`,
                    }}
                    className="pointer-events-none absolute -translate-y-full bg-ink px-1.5 text-xs font-semibold text-sheet"
                  >
                    Face
                  </div>
                ))}
              </>
            )}
          </div>
        )}
      </div>

      <div className="flex flex-wrap gap-x-5 gap-y-1 border-t border-table-line px-4 py-2 text-sm">
        <span>How sure the reading is:</span>
        {[
          { label: '95% and up, or checked', color: 'var(--color-good)' },
          { label: '60 to 94%', color: 'var(--color-fair)' },
          { label: 'below 60%', color: 'var(--color-poor)' },
        ].map(({ label, color }) => (
          <span key={label} className="inline-flex items-center gap-1.5">
            <span className="h-3 w-4 border-2 bg-white" style={{ borderColor: color }} />
            {label}
          </span>
        ))}
      </div>
    </div>
  );
}
