import { useCallback, useEffect, useState } from 'react';
import { Loader2 } from 'lucide-react';
import { Link } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import { categoryLabel } from '../components/common/CategoryBadge';
import type { ModelMetricsDto, ReadingAccuracyDto } from '../types/api';

function formatTimestamp(iso: string): string {
  const dt = new Date(iso);
  if (Number.isNaN(dt.getTime())) return iso;
  return dt.toLocaleString();
}

const percent = (value: number, digits = 1) => `${(value * 100).toFixed(digits)}%`;

export function AnalyticsPage() {
  const [metrics, setMetrics] = useState<ModelMetricsDto | null>(null);
  const [reading, setReading] = useState<ReadingAccuracyDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [retraining, setRetraining] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [banner, setBanner] = useState<string | null>(null);

  const loadMetrics = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const data = await apiClient.getMlMetrics();
      setMetrics(data);
    } catch (err) {
      setError(
        err instanceof ApiError
          ? err.message
          : 'Failed to load ML metrics from the AI engine.',
      );
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadMetrics();
    apiClient
      .getReadingAccuracy()
      .then(setReading)
      .catch(() => {
        // The rest of the page does not depend on it.
      });
  }, [loadMetrics]);

  const handleRetrain = async () => {
    setRetraining(true);
    setError(null);
    setBanner(null);
    try {
      const updated = await apiClient.retrainMlModel();
      setMetrics(updated);
      setBanner(`The model was retrained. Now using ${updated.modelVersion}.`);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to trigger model retrain.');
    } finally {
      setRetraining(false);
    }
  };

  if (loading) {
    return (
      <p className="flex flex-1 items-center justify-center gap-2 text-lg text-soft">
        <Loader2 className="h-5 w-5 animate-spin" />
        Loading the model record…
      </p>
    );
  }

  const labels = metrics?.labels?.length ? metrics.labels : ['IdCard', 'Document', 'Form'];
  const matrix = labels.map((_, row) => labels.map((_, col) => metrics?.confusionMatrix?.[row]?.[col] ?? 0));
  const correct = matrix.reduce((sum, row, idx) => sum + row[idx], 0);
  const tested = matrix.flat().reduce((sum, count) => sum + count, 0);

  return (
    <div className="mx-auto w-full max-w-[1500px] px-4 pt-6 pb-16 sm:px-8">
      {error && (
        <p role="alert" className="notice notice-error mb-4">
          {error}
        </p>
      )}
      {banner && (
        <p role="status" className="notice mb-4">
          {banner}
        </p>
      )}

      {metrics && (
        <>
          <header className="grid items-end gap-x-12 gap-y-6 lg:grid-cols-[auto_1fr]">
            <p className="heading text-[clamp(7rem,21vw,19rem)] tracking-tight">
              {percent(metrics.accuracy)}
            </p>
            <div className="pb-6">
              <h1 className="heading max-w-[14ch] text-5xl">of documents get the right type</h1>
              <p className="mt-4 max-w-[52ch] text-lg text-soft">
                Model {metrics.modelVersion} sorted {correct} of {tested} documents correctly in 5-fold
                cross-validation, always judged on documents left out of training. How well the text
                itself was read is a separate question, answered below.
              </p>
              <button
                type="button"
                disabled={retraining}
                onClick={() => void handleRetrain()}
                className="btn btn-solid mt-6 text-lg"
              >
                {retraining && <Loader2 className="h-4 w-4 animate-spin" />}
                {retraining ? 'Retraining…' : 'Retrain the model'}
              </button>
            </div>
          </header>

          <div className="mt-8 grid border-2 border-ink bg-sheet lg:grid-cols-[1.2fr_1fr]">
            <section className="p-4 sm:p-8 lg:border-r-2 lg:border-ink">
              <h2 className="heading text-4xl">Where it goes wrong</h2>
              <p className="mt-1 text-soft">Each row is a real type. Red cells are mistakes.</p>
              <div className="mt-5 overflow-x-auto">
                <table className="w-full table-fixed border-collapse">
                  <thead>
                    <tr className="text-left text-sm text-soft">
                      <th scope="col" className="w-24 pb-2 font-semibold sm:w-28">
                        Really is
                      </th>
                      {labels.map((label) => (
                        <th key={label} scope="col" className="pb-2 pl-2 font-semibold sm:pl-3">
                          Read as {categoryLabel(label)}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {matrix.map((row, rowIdx) => (
                      <tr key={labels[rowIdx]}>
                        <th scope="row" className="pr-3 text-left text-lg font-bold">
                          {categoryLabel(labels[rowIdx])}
                        </th>
                        {row.map((count, colIdx) => (
                          <td
                            key={labels[colIdx]}
                            className={`heading h-20 border-2 border-ink px-2 text-3xl sm:h-24 sm:px-3 sm:text-5xl ${
                              rowIdx === colIdx
                                ? 'bg-ink text-sheet'
                                : count > 0
                                  ? 'text-poor'
                                  : 'text-rule'
                            }`}
                          >
                            {count}
                          </td>
                        ))}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>

            <section className="border-t-2 border-ink p-4 sm:p-8 lg:border-t-0">
              <h2 className="heading text-4xl">By type</h2>
              <p className="mt-1 text-soft">
                Precision: how often the answer is right. Recall: how many of that type it finds.
              </p>
              <div className="mt-5 overflow-x-auto">
                <table className="w-full text-right whitespace-nowrap">
                  <thead>
                    <tr className="border-b-2 border-ink text-sm text-soft">
                      <th scope="col" className="py-2 text-left font-semibold">
                        Type
                      </th>
                      <th scope="col" className="pl-3 font-semibold">
                        Precision
                      </th>
                      <th scope="col" className="pl-3 font-semibold">
                        Recall
                      </th>
                      <th scope="col" className="pl-3 font-semibold">
                        F1
                      </th>
                      <th scope="col" className="pl-3 font-semibold">
                        Samples
                      </th>
                    </tr>
                  </thead>
                  <tbody className="font-mono text-xs tabular-nums sm:text-sm [&_td]:pl-3">
                    {labels.map((label) => {
                      const stat = metrics.perClass?.[label];
                      return (
                        <tr key={label} className="border-b border-rule">
                          <th scope="row" className="py-3.5 text-left font-sans text-lg font-bold">
                            {categoryLabel(label)}
                          </th>
                          <td>{stat ? percent(stat.precision) : '–'}</td>
                          <td>{stat ? percent(stat.recall) : '–'}</td>
                          <td>{stat ? percent(stat.f1) : '–'}</td>
                          <td>{metrics.classCounts?.[label] ?? stat?.support ?? 0}</td>
                        </tr>
                      );
                    })}
                    <tr>
                      <th scope="row" className="py-3.5 text-left font-sans text-lg font-bold">
                        All
                      </th>
                      <td />
                      <td />
                      <td>
                        <span className="double-rule pb-1 font-bold">{percent(metrics.macroF1)}</span>
                      </td>
                      <td>
                        <span className="double-rule pb-1 font-bold">{metrics.totalSamples}</span>
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
              <p className="mt-4 text-soft">
                {metrics.seedSamples} samples came with the project and {metrics.activeLearningSamples} were
                confirmed by reviewers.
              </p>
            </section>
          </div>

          {reading && <ReadingAccuracy reading={reading} />}

          <section className="mt-12">
            <h2 className="heading text-4xl">Model versions</h2>
            {metrics.history.length === 0 ? (
              <p className="mt-2 text-soft">No earlier versions yet.</p>
            ) : (
              <ol className="mt-4 border-t-2 border-ink">
                {metrics.history.map((item) => (
                  <li
                    key={item.modelVersion}
                    className="flex flex-wrap items-baseline gap-x-8 gap-y-1 border-b border-rule py-3"
                  >
                    <span className="w-28 text-lg font-bold">
                      <span className={item.modelVersion === metrics.modelVersion ? 'bg-marker px-1.5' : ''}>
                        {item.modelVersion}
                      </span>
                      {item.modelVersion === metrics.modelVersion && (
                        <span className="ml-2 text-sm font-normal text-soft">in use</span>
                      )}
                    </span>
                    <span>{item.totalSamples} samples</span>
                    <span>{percent(item.accuracy)} accuracy</span>
                    <span>{percent(item.macroF1)} macro F1</span>
                    <time className="text-soft sm:ml-auto">{formatTimestamp(item.trainedAtUtc)}</time>
                  </li>
                ))}
              </ol>
            )}
          </section>
        </>
      )}
    </div>
  );
}

function ReadingAccuracy({ reading }: { reading: ReadingAccuracyDto }) {
  const { checkedLines, correctedLines, characterAccuracy, waitingLines } = reading;
  return (
    <section className="mt-12 grid items-end gap-x-12 gap-y-4 border-t-2 border-ink pt-8 lg:grid-cols-[auto_1fr]">
      {characterAccuracy !== null && (
        <p className="heading text-[clamp(5rem,13vw,11rem)] tracking-tight">{percent(characterAccuracy)}</p>
      )}
      <div className="pb-3">
        <h2 className="heading text-4xl">
          {characterAccuracy === null ? 'Reading accuracy is not measured yet' : 'of characters were read right'}
        </h2>
        <p className="mt-3 max-w-[60ch] text-lg text-soft">
          {characterAccuracy === null
            ? 'It is measured by comparing what was read with what people confirm or correct. Check a few lines to get the first number.'
            : `Measured on the ${checkedLines} ${checkedLines === 1 ? 'line' : 'lines'} people have checked in your documents, of which ${correctedLines} needed a correction. Those are mostly the lines the reader was unsure about, so this is a strict measure.`}
        </p>
        {waitingLines > 0 && (
          <Link to="/review" className="btn mt-4">
            Check {waitingLines} more {waitingLines === 1 ? 'line' : 'lines'}
          </Link>
        )}
      </div>
    </section>
  );
}
