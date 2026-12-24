import { useEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { Loader2 } from 'lucide-react';
import { apiClient } from '../api/client';
import { useT } from '../i18n';
import { isSheet, type Corners, type Point } from './perspective';
import { straighten, toJpeg, toPreview } from './photo';

const INSET: Corners = [
  { x: 0.06, y: 0.06 },
  { x: 0.94, y: 0.06 },
  { x: 0.94, y: 0.94 },
  { x: 0.06, y: 0.94 },
];

const ARROWS: Record<string, [number, number]> = {
  ArrowLeft: [-1, 0],
  ArrowRight: [1, 0],
  ArrowUp: [0, -1],
  ArrowDown: [0, 1],
};

const clamp = (value: number) => Math.min(1, Math.max(0, value));

interface PhotoCropperProps {
  photo: HTMLCanvasElement;
  onDone: (page: Blob) => void;
  onCancel: () => void;
}

/** Lets a person put the four corners on the sheet, starting from where the server thinks they are. */
export function PhotoCropper({ photo, onDone, onCancel }: PhotoCropperProps) {
  const t = useT();
  const [corners, setCorners] = useState<Corners>(INSET);
  const [url, setUrl] = useState<string | null>(null);
  const [looking, setLooking] = useState(true);
  const [saving, setSaving] = useState(false);
  const [failed, setFailed] = useState(false);
  const frameRef = useRef<HTMLDivElement | null>(null);
  const moved = useRef(false);

  useEffect(() => {
    let cancelled = false;
    let previewUrl: string | null = null;
    void (async () => {
      try {
        const preview = await toPreview(photo);
        if (cancelled) return;
        previewUrl = URL.createObjectURL(preview);
        setUrl(previewUrl);
        const found = await apiClient.findPageCorners(preview);
        // A suggestion that comes late must not undo what the person already did.
        if (!cancelled && found && !moved.current) setCorners(found);
      } catch {
        // Only a suggestion: without it the corners are placed by hand.
      } finally {
        if (!cancelled) setLooking(false);
      }
    })();
    return () => {
      cancelled = true;
      if (previewUrl) URL.revokeObjectURL(previewUrl);
    };
  }, [photo]);

  const move = (index: number, to: (corner: Point) => Point) => {
    moved.current = true;
    setCorners((current) => {
      const next = [...current] as Corners;
      const { x, y } = to(current[index]);
      next[index] = { x: clamp(x), y: clamp(y) };
      return next;
    });
  };

  const handlePointerMove = (index: number, e: PointerEvent<HTMLButtonElement>) => {
    const frame = frameRef.current?.getBoundingClientRect();
    if (!frame || !e.currentTarget.hasPointerCapture(e.pointerId)) return;
    move(index, () => ({ x: (e.clientX - frame.left) / frame.width, y: (e.clientY - frame.top) / frame.height }));
  };

  const handleKeyDown = (index: number, e: KeyboardEvent) => {
    const arrow = ARROWS[e.key];
    if (!arrow) return;
    e.preventDefault();
    const step = e.shiftKey ? 0.05 : 0.005;
    move(index, ({ x, y }) => ({ x: x + arrow[0] * step, y: y + arrow[1] * step }));
  };

  const finish = async (make: () => Promise<Blob>) => {
    setSaving(true);
    setFailed(false);
    try {
      onDone(await make());
    } catch {
      setFailed(true);
      setSaving(false);
    }
  };

  const valid = isSheet(corners);

  return (
    <div>
      <p className="mt-3 text-soft">{t.capture.hint}</p>
      <div className="mt-4 flex justify-center border-2 border-ink bg-table p-5">
        {url ? (
          <div ref={frameRef} className="relative select-none">
            <img src={url} alt={t.capture.photo} draggable={false} className="block max-h-[52dvh] max-w-full" />
            <svg
              viewBox="0 0 100 100"
              preserveAspectRatio="none"
              aria-hidden
              className="pointer-events-none absolute inset-0 h-full w-full"
            >
              <path
                d={`M0 0H100V100H0Z M${corners.map(({ x, y }) => `${x * 100} ${y * 100}`).join('L')}Z`}
                fillRule="evenodd"
                className="fill-black/50"
              />
              <polygon
                points={corners.map(({ x, y }) => `${x * 100},${y * 100}`).join(' ')}
                vectorEffect="non-scaling-stroke"
                className={`fill-none stroke-3 ${valid ? 'stroke-marker' : 'stroke-poor'}`}
              />
            </svg>
            {corners.map(({ x, y }, index) => (
              <button
                key={index}
                type="button"
                disabled={saving}
                aria-label={t.capture.corners[index]}
                onPointerDown={(e) => e.currentTarget.setPointerCapture(e.pointerId)}
                onPointerMove={(e) => handlePointerMove(index, e)}
                onKeyDown={(e) => handleKeyDown(index, e)}
                style={{ left: `${x * 100}%`, top: `${y * 100}%` }}
                className="absolute h-12 w-12 -translate-x-1/2 -translate-y-1/2 cursor-move touch-none rounded-full border-4 border-marker bg-marker/20 outline-offset-2"
              />
            ))}
          </div>
        ) : (
          <Loader2 className="m-16 h-8 w-8 animate-spin text-sheet" />
        )}
      </div>
      <p aria-live="polite" className="mt-2 min-h-6 text-sm text-soft">
        {failed ? t.capture.failed : !valid ? t.capture.crossed : looking ? t.capture.looking : ''}
      </p>
      <div className="mt-3 flex flex-wrap items-center gap-x-5 gap-y-3">
        <button
          type="button"
          disabled={saving || !url || !valid}
          onClick={() => void finish(() => straighten(photo, corners))}
          className="btn btn-solid text-lg"
        >
          {saving && <Loader2 className="h-4 w-4 animate-spin" />}
          {t.capture.crop}
        </button>
        <button type="button" disabled={saving} onClick={() => void finish(() => toJpeg(photo))} className="btn">
          {t.capture.whole}
        </button>
        <button type="button" disabled={saving} onClick={onCancel} className="link text-soft">
          {t.common.cancel}
        </button>
      </div>
    </div>
  );
}
