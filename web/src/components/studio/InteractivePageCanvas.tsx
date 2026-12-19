import { useState, type MouseEvent as ReactMouseEvent } from 'react';
import {
  ChevronLeft,
  ChevronRight,
  Eye,
  EyeOff,
  RotateCw,
  ScanFace,
  ZoomIn,
  ZoomOut,
  Maximize2,
} from 'lucide-react';
import { buildProtectedImageUrl } from '../../api/client';
import type { DocumentPageDto } from '../../types/api';

interface InteractivePageCanvasProps {
  page: DocumentPageDto | null;
  pageCount: number;
  currentPage: number;
  onPageChange: (pageNumber: number) => void;
  accessToken: string | null;
  hoveredLineIndex: number | null;
  onHoverLine: (lineIndex: number | null) => void;
  onSelectLine?: (lineIndex: number) => void;
}

function getBoxStrokeColor(confidence: number, isHighlighted: boolean): string {
  if (isHighlighted) return '#22d3ee';
  if (confidence >= 0.85) return '#34d399';
  if (confidence >= 0.6) return '#fbbf24';
  return '#fb7185';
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
    <div className="flex h-full flex-col overflow-hidden rounded-xl border border-slate-800 bg-slate-900/70">
      {/* Canvas Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 bg-slate-950/60 px-3 py-2">
        <div className="flex flex-wrap items-center gap-1.5">
          <button
            type="button"
            onClick={handleZoomOut}
            aria-label="Zoom Out"
            title="Zoom Out"
            className="inline-flex items-center gap-1 rounded-lg border border-slate-700/80 bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition hover:border-slate-600 hover:bg-slate-800"
          >
            <ZoomOut className="h-3.5 w-3.5" />
            <span className="hidden sm:inline">Zoom Out</span>
          </button>
          <span className="min-w-[3.25rem] text-center font-mono text-xs text-slate-300">
            {Math.round(zoom * 100)}%
          </span>
          <button
            type="button"
            onClick={handleZoomIn}
            aria-label="Zoom In"
            title="Zoom In"
            className="inline-flex items-center gap-1 rounded-lg border border-slate-700/80 bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition hover:border-slate-600 hover:bg-slate-800"
          >
            <ZoomIn className="h-3.5 w-3.5" />
            <span className="hidden sm:inline">Zoom In</span>
          </button>
          <button
            type="button"
            onClick={handleReset}
            aria-label="Reset 100%"
            title="Reset 100%"
            className="inline-flex items-center gap-1 rounded-lg border border-slate-700/80 bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition hover:border-slate-600 hover:bg-slate-800"
          >
            <Maximize2 className="h-3.5 w-3.5" />
            <span>Reset 100%</span>
          </button>
          <button
            type="button"
            onClick={handleRotate}
            aria-label="Rotate 90°"
            title="Rotate 90°"
            className="inline-flex items-center gap-1 rounded-lg border border-slate-700/80 bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition hover:border-slate-600 hover:bg-slate-800"
          >
            <RotateCw className="h-3.5 w-3.5" />
            <span className="hidden md:inline">Rotate 90°</span>
          </button>
          <button
            type="button"
            onClick={() => setShowBoxes((v) => !v)}
            aria-label="Toggle Boxes"
            aria-pressed={showBoxes}
            className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-xs font-medium transition ${
              showBoxes
                ? 'border-indigo-500/50 bg-indigo-500/15 text-indigo-200'
                : 'border-slate-700/80 bg-slate-900 text-slate-400 hover:text-slate-200'
            }`}
          >
            {showBoxes ? <Eye className="h-3.5 w-3.5" /> : <EyeOff className="h-3.5 w-3.5" />}
            <span>Toggle Boxes</span>
          </button>
        </div>

        {/* Page Selector */}
        <div className="flex items-center gap-1.5">
          <button
            type="button"
            onClick={() => onPageChange(Math.max(1, currentPage - 1))}
            disabled={currentPage <= 1}
            aria-label="Previous Page"
            className="rounded-lg border border-slate-700/80 bg-slate-900 p-1.5 text-slate-300 transition hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-40"
          >
            <ChevronLeft className="h-3.5 w-3.5" />
          </button>
          <span className="px-1.5 font-mono text-xs text-slate-300">
            Page {currentPage} of {Math.max(1, pageCount)}
          </span>
          <button
            type="button"
            onClick={() => onPageChange(Math.min(pageCount, currentPage + 1))}
            disabled={currentPage >= pageCount}
            aria-label="Next Page"
            className="rounded-lg border border-slate-700/80 bg-slate-900 p-1.5 text-slate-300 transition hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-40"
          >
            <ChevronRight className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* Confidence Legend */}
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-800/70 bg-slate-950/30 px-3 py-1.5 text-[11px] text-slate-400">
        <div className="flex flex-wrap items-center gap-3">
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-sm border border-emerald-400 bg-emerald-400/20" />
            High (&ge;85%)
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-sm border border-amber-400 bg-amber-400/20" />
            Medium (60–84%)
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-sm border border-rose-400 bg-rose-400/20" />
            Low (&lt;60%)
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="h-2.5 w-2.5 rounded-sm border border-dashed border-sky-400 bg-sky-400/15" />
            Face Detected
          </span>
        </div>
        <span className="text-slate-500">Drag canvas to pan • Hover box to inspect line</span>
      </div>

      {/* Interactive Pan/Zoom Stage */}
      <div
        onMouseDown={handleMouseDown}
        onMouseMove={handleMouseMove}
        onMouseUp={handleMouseUp}
        onMouseLeave={handleMouseUp}
        className={`relative flex flex-1 items-center justify-center overflow-auto bg-[radial-gradient(#1e293b_1px,transparent_1px)] [background-size:20px_20px] p-6 ${
          dragOrigin ? 'cursor-grabbing' : 'cursor-grab'
        }`}
      >
        {!page ? (
          <div className="text-sm text-slate-400">No rendered page available for this document.</div>
        ) : (
          <div
            className="relative inline-block max-w-full shadow-2xl shadow-black/60 transition-transform duration-150 ease-out"
            style={{
              transform: `translate(${pan.x}px, ${pan.y}px) scale(${zoom}) rotate(${rotation}deg)`,
              transformOrigin: 'center center',
            }}
          >
            <img
              src={protectedSrc}
              alt={`Document page ${page.pageNumber}`}
              draggable={false}
              className="block max-h-[72vh] w-auto select-none rounded-md border border-slate-700/80 bg-white object-contain"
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
                        fill="rgba(56, 189, 248, 0.12)"
                        stroke="#38bdf8"
                        strokeWidth={3}
                        strokeDasharray="10 6"
                        rx={4}
                      />
                    );
                  })}

                  {page.lines.map((line) => {
                    const isHighlighted = hoveredLineIndex === line.lineIndex;
                    const strokeColor = getBoxStrokeColor(line.confidence, isHighlighted);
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
                        fill={
                          isHighlighted
                            ? 'rgba(250, 204, 21, 0.24)'
                            : 'rgba(15, 23, 42, 0.04)'
                        }
                        stroke={strokeColor}
                        strokeWidth={isHighlighted ? 3.5 : 2}
                        rx={2}
                        className="cursor-pointer transition-colors"
                        onMouseEnter={() => onHoverLine(line.lineIndex)}
                        onMouseLeave={() => onHoverLine(null)}
                        onClick={() => onSelectLine?.(line.lineIndex)}
                      />
                    );
                  })}
                </svg>

                {/* Crisp non-distorted [Face Detected] overlay badges */}
                {page.faceBoxes.map((face, idx) => (
                  <div
                    key={`face-badge-${idx}`}
                    style={{
                      left: `${face.x1 * 100}%`,
                      top: `${Math.max(0, face.y1 * 100)}%`,
                    }}
                    className="pointer-events-none absolute -translate-y-full pb-1"
                  >
                    <span className="inline-flex items-center gap-1 rounded bg-sky-500/90 px-1.5 py-0.5 text-[10px] font-semibold tracking-wide text-slate-950 shadow">
                      <ScanFace className="h-3 w-3" />
                      [Face Detected]
                    </span>
                  </div>
                ))}
              </>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
