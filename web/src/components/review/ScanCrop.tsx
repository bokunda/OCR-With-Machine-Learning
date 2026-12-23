import { buildProtectedImageUrl } from '../../api/client';
import type { ReviewLineDto } from '../../types/api';
import { useT } from '../../i18n';

/** The part of the page around one line, with the line under the marker. */
export function ScanCrop({ line, accessToken }: { line: ReviewLineDto; accessToken: string | null }) {
  const t = useT();
  const { pageWidth, pageHeight, box } = line;
  const x = box.x1 * pageWidth;
  const y = box.y1 * pageHeight;
  const width = Math.max(1, (box.x2 - box.x1) * pageWidth);
  const height = Math.max(1, (box.y2 - box.y1) * pageHeight);
  const margin = height * 1.5;

  return (
    <svg
      role="img"
      aria-label={t.review.cropLabel(line.pageNumber, line.documentName)}
      viewBox={`${x - margin} ${y - margin} ${width + margin * 2} ${height + margin * 2}`}
      className="block h-full w-full"
    >
      {/* Scans can be transparent, so give them paper to lie on. */}
      <rect width={pageWidth} height={pageHeight} fill="#fff" />
      <image
        href={buildProtectedImageUrl(line.imageUrl, accessToken)}
        width={pageWidth}
        height={pageHeight}
        preserveAspectRatio="none"
      />
      <rect
        x={x}
        y={y}
        width={width}
        height={height}
        fill="var(--color-marker)"
        style={{ mixBlendMode: 'multiply' }}
      />
      {/* Keeps the line findable on dark scans, where the marker itself darkens. */}
      <rect
        x={x}
        y={y}
        width={width}
        height={height}
        fill="none"
        stroke="var(--color-marker)"
        strokeWidth={3}
        vectorEffect="non-scaling-stroke"
      />
    </svg>
  );
}
