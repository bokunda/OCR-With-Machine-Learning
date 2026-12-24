import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Loader2 } from 'lucide-react';
import { Link } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import { Confidence, REVIEW_THRESHOLD } from '../components/common/CategoryBadge';
import { ScanCrop } from '../components/review/ScanCrop';
import { useAuth } from '../context/AuthContext';
import type { ReviewQueueDto } from '../types/api';
import { errorText, useT } from '../i18n';

const EMPTY_QUEUE_POLL_MS = 5000;

export function ReviewPage() {
  const t = useT();
  const { accessToken } = useAuth();
  const [queue, setQueue] = useState<ReviewQueueDto | null>(null);
  const [index, setIndex] = useState(0);
  const [texts, setTexts] = useState<Record<string, string>>({});
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const inputRef = useRef<HTMLInputElement | null>(null);

  const loadQueue = useCallback(async () => {
    try {
      const next = await apiClient.getReviewQueue();
      setQueue(next);
      setIndex(0);
      setTexts({});
      setChecked(new Set());
    } catch (err) {
      setError(errorText(err, (t) => t.review.loadFailed));
    }
  }, []);

  useEffect(() => {
    void loadQueue();
  }, [loadQueue]);

  // Documents may still be on their way through the reader.
  const isEmpty = queue?.lines.length === 0;
  useEffect(() => {
    if (!isEmpty) return;
    const timer = window.setInterval(() => void loadQueue(), EMPTY_QUEUE_POLL_MS);
    return () => window.clearInterval(timer);
  }, [isEmpty, loadQueue]);

  const line = queue?.lines[index];
  const lineId = line?.lineId;
  useEffect(() => {
    // On a phone this would throw the keyboard over the scan.
    if (lineId && window.matchMedia?.('(pointer: fine)').matches) {
      inputRef.current?.focus();
    }
  }, [lineId]);

  if (!queue) {
    return error ? (
      <div className="mx-auto w-full max-w-[1500px] px-4 pt-6 sm:px-8">
        <p role="alert" className="notice notice-error">
          {error}
        </p>
      </div>
    ) : (
      <p className="flex flex-1 items-center justify-center gap-2 text-lg text-soft">
        <Loader2 className="h-5 w-5 animate-spin" />
        {t.review.loading}
      </p>
    );
  }

  if (!line) {
    return (
      <div className="mx-auto w-full max-w-[1500px] px-4 pt-10 pb-16 sm:px-8">
        <h1 className="heading text-[clamp(3.5rem,10vw,8rem)]">{t.review.emptyTitle}</h1>
        <p className="mt-4 max-w-[52ch] text-lg text-soft">{t.review.emptyText}</p>
        <Link to="/workspace" className="btn btn-solid mt-6 text-lg">
          {t.review.goToDocuments}
        </Link>
      </div>
    );
  }

  const text = texts[line.lineId] ?? line.text;
  const remaining = queue.total - checked.size;

  const confirm = async () => {
    if (saving) return;
    setSaving(true);
    setError(null);
    try {
      await apiClient.checkLine(line.lineId, text);
    } catch (err) {
      setError(errorText(err, (t) => t.review.saveFailed));
      // A line that no longer exists has nothing left to check.
      if (!(err instanceof ApiError && err.status === 404)) {
        setSaving(false);
        return;
      }
    }

    const nowChecked = new Set(checked).add(line.lineId);
    setChecked(nowChecked);
    const isOpen = (i: number) => !nowChecked.has(queue.lines[i].lineId);
    const order = queue.lines.map((_, i) => (index + 1 + i) % queue.lines.length);
    const next = order.find(isOpen);
    if (next === undefined) {
      await loadQueue();
    } else {
      setIndex(next);
    }
    setSaving(false);
  };

  const move = (step: 1 | -1) => {
    setError(null);
    setIndex((i) => (i + step + queue.lines.length) % queue.lines.length);
  };

  const handleKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (!saving) move(e.key === 'ArrowDown' ? 1 : -1);
    }
  };

  return (
    <div className="mx-auto w-full max-w-[1500px] px-4 pt-4 pb-16 sm:px-8">
      <header className="flex flex-wrap items-end gap-x-8 gap-y-2">
        <h1 className="heading text-[clamp(3rem,8vw,6.5rem)]">{t.review.title(remaining)}</h1>
        <p className="max-w-[44ch] pb-2 text-soft">{t.review.intro}</p>
      </header>

      <div className="mt-6 grid border-2 border-ink lg:grid-cols-[1.6fr_1fr]">
        <section aria-label={t.review.currentLine} className="flex min-w-0 flex-col lg:border-r-2 lg:border-ink">
          <div className="h-[clamp(9rem,28vh,18rem)] bg-table p-4 sm:p-6">
            <ScanCrop line={line} accessToken={accessToken} />
          </div>

          <form
            onSubmit={(e) => {
              e.preventDefault();
              void confirm();
            }}
            className="flex-1 border-t-2 border-ink bg-sheet px-4 py-5 sm:px-8 sm:py-7"
          >
            <div className="flex items-end gap-5">
              <input
                ref={inputRef}
                type="text"
                aria-label={t.review.lineText}
                autoComplete="off"
                autoCorrect="off"
                spellCheck={false}
                value={text}
                readOnly={saving}
                onChange={(e) => setTexts((prev) => ({ ...prev, [line.lineId]: e.target.value }))}
                onKeyDown={handleKeyDown}
                className="field min-w-0 flex-1 font-mono text-lg sm:text-2xl"
              />
              <Confidence value={line.confidence} good={REVIEW_THRESHOLD} />
            </div>
            {text !== line.text && (
              <p className="mt-2 font-mono text-sm break-words text-soft">
                {t.review.readAs} {line.text}
              </p>
            )}

            <p className="mt-3 text-soft">
              <Link
                to={`/documents/${line.documentId}?line=${line.pageNumber}-${line.lineIndex}`}
                className="link break-all"
              >
                {line.documentName}
              </Link>
              {t.review.where(line.pageNumber, line.folderName)}
            </p>

            {error && (
              <p role="alert" className="notice notice-error mt-4">
                {error}
              </p>
            )}

            <div className="mt-6 flex flex-wrap items-center gap-x-5 gap-y-3">
              <button type="submit" disabled={saving} className="btn btn-solid text-lg">
                {text === line.text ? t.review.correct : t.review.saveCorrection}
              </button>
              <button type="button" disabled={saving} onClick={() => move(1)} className="btn text-lg">
                {t.review.skip}
              </button>
              <p className="hidden text-sm text-soft [@media(pointer:fine)]:block">
                {t.review.keys[0]}
                <span aria-label={t.review.arrowDown}>↓</span>
                {t.review.keys[1]}
                <span aria-label={t.review.arrowUp}>↑</span>
                {t.review.keys[2]}
              </p>
            </div>
          </form>
        </section>

        <ol
          aria-label={t.review.list}
          className="hidden max-h-[calc(100dvh-17rem)] min-h-96 overflow-y-auto bg-sheet lg:block"
        >
          {queue.lines.map((item, i) => {
            const isChecked = checked.has(item.lineId);
            return (
              <li key={item.lineId} className="border-b border-rule">
                <button
                  type="button"
                  aria-current={i === index ? 'true' : undefined}
                  disabled={saving}
                  onClick={() => {
                    setError(null);
                    setIndex(i);
                  }}
                  className={`flex w-full items-center gap-4 px-5 py-2.5 text-left ${
                    i === index ? 'bg-marker' : 'hover:bg-marker/35'
                  }`}
                >
                  <span
                    className={`min-w-0 flex-1 truncate font-mono text-sm ${isChecked ? 'text-soft' : ''}`}
                  >
                    {texts[item.lineId] ?? item.text}
                  </span>
                  {isChecked ? (
                    <span className="w-14 font-mono text-xs text-good">{t.review.checked}</span>
                  ) : (
                    <Confidence value={item.confidence} good={REVIEW_THRESHOLD} />
                  )}
                </button>
              </li>
            );
          })}
        </ol>
      </div>
    </div>
  );
}
