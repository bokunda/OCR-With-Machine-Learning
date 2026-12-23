import { useCallback, useEffect, useState } from 'react';
import {
  Activity,
  Award,
  Cpu,
  Database,
  History,
  Loader2,
  RefreshCw,
} from 'lucide-react';
import { apiClient, ApiError } from '../api/client';
import type { ModelMetricsDto } from '../types/api';

function formatTimestamp(iso: string): string {
  const dt = new Date(iso);
  if (Number.isNaN(dt.getTime())) return iso;
  return dt.toLocaleString();
}

export function AnalyticsPage() {
  const [metrics, setMetrics] = useState<ModelMetricsDto | null>(null);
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
  }, [loadMetrics]);

  const handleRetrain = async () => {
    setRetraining(true);
    setError(null);
    setBanner(null);
    try {
      const updated = await apiClient.retrainMlModel();
      setMetrics(updated);
      setBanner(
        `Model retrained successfully (${updated.modelVersion}) • 5-Fold Macro-F1: ${(
          updated.macroF1 * 100
        ).toFixed(1)}%`,
      );
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Failed to trigger model retrain.');
    } finally {
      setRetraining(false);
    }
  };

  if (loading) {
    return (
      <div className="flex h-[70vh] items-center justify-center text-sm text-slate-400">
        <Loader2 className="mr-2 h-5 w-5 animate-spin text-indigo-400" />
        Loading ML Analytics...
      </div>
    );
  }

  const labels = metrics?.labels?.length ? metrics.labels : ['IdCard', 'Document', 'Form'];

  return (
    <div className="mx-auto max-w-[1600px] space-y-6 px-4 py-6 sm:px-6">
      {/* Header */}
      <div className="flex flex-wrap items-center justify-between gap-4 rounded-2xl border border-slate-800 bg-slate-900/75 px-6 py-5">
        <div>
          <h1 className="text-xl font-bold tracking-tight text-white">
            ML Metrics &amp; Active Learning Analytics
          </h1>
          <p className="mt-1 text-xs text-slate-400">
            5-fold stratified cross-validation evaluation, per-class metrics, confusion matrix
            heatmap, and versioned TF-IDF + calibrated LinearSVC retraining
          </p>
        </div>

        <button
          type="button"
          disabled={retraining}
          onClick={() => void handleRetrain()}
          className="inline-flex items-center gap-2 rounded-xl bg-indigo-600 px-4 py-2.5 text-xs font-semibold text-white shadow-lg shadow-indigo-600/20 transition hover:bg-indigo-500 disabled:cursor-not-allowed disabled:opacity-50"
        >
          <RefreshCw className={`h-4 w-4 ${retraining ? 'animate-spin' : ''}`} />
          <span>{retraining ? 'Retraining Model...' : 'Retrain Model Now'}</span>
        </button>
      </div>

      {error && (
        <div className="rounded-xl border border-rose-500/40 bg-rose-500/10 px-4 py-3 text-xs text-rose-200">
          {error}
        </div>
      )}

      {banner && (
        <div className="rounded-xl border border-emerald-500/40 bg-emerald-500/10 px-4 py-3 text-xs text-emerald-200">
          {banner}
        </div>
      )}

      {metrics && (
        <>
          {/* KPI Cards */}
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 xl:grid-cols-4">
            <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5">
              <div className="flex items-center justify-between text-xs font-medium text-slate-400">
                <span>Active Model Version</span>
                <Cpu className="h-4 w-4 text-indigo-400" />
              </div>
              <div className="mt-2 font-mono text-2xl font-bold text-white">
                {metrics.modelVersion}
              </div>
              <div className="mt-1 text-[11px] text-slate-400">
                Trained {formatTimestamp(metrics.trainedAtUtc)}
              </div>
            </div>

            <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5">
              <div className="flex items-center justify-between text-xs font-medium text-slate-400">
                <span>5-Fold CV Macro-F1</span>
                <Award className="h-4 w-4 text-emerald-400" />
              </div>
              <div className="mt-2 font-mono text-2xl font-bold text-emerald-300">
                {(metrics.macroF1 * 100).toFixed(1)}%
              </div>
              <div className="mt-1 text-[11px] text-slate-400">
                Balanced across {labels.length} document classes
              </div>
            </div>

            <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5">
              <div className="flex items-center justify-between text-xs font-medium text-slate-400">
                <span>CV Accuracy</span>
                <Activity className="h-4 w-4 text-sky-400" />
              </div>
              <div className="mt-2 font-mono text-2xl font-bold text-sky-300">
                {(metrics.accuracy * 100).toFixed(1)}%
              </div>
              <div className="mt-1 text-[11px] text-slate-400">
                Out-of-fold validation predictions
              </div>
            </div>

            <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5">
              <div className="flex items-center justify-between text-xs font-medium text-slate-400">
                <span>Total Samples</span>
                <Database className="h-4 w-4 text-violet-400" />
              </div>
              <div className="mt-2 font-mono text-2xl font-bold text-white">
                {metrics.totalSamples}
              </div>
              <div className="mt-1 text-[11px] text-slate-400">
                {metrics.seedSamples} Seed + {metrics.activeLearningSamples} Verified Active Learning
              </div>
            </div>
          </div>

          {/* Per-Class Table & 3x3 Confusion Matrix Heatmap */}
          <div className="grid grid-cols-1 gap-6 xl:grid-cols-12">
            {/* Per-Class Metrics */}
            <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5 xl:col-span-6">
              <h2 className="text-sm font-semibold text-white">Per-Class Performance</h2>
              <p className="mt-0.5 text-xs text-slate-400">
                Precision, recall, F1 score, and sample support from 5-fold cross-validation
              </p>

              <div className="mt-4 overflow-x-auto">
                <table className="w-full text-left text-xs">
                  <thead>
                    <tr className="border-b border-slate-800 text-[11px] uppercase tracking-wider text-slate-400">
                      <th className="py-2 pr-3">Class</th>
                      <th className="px-3 py-2 text-right">Precision</th>
                      <th className="px-3 py-2 text-right">Recall</th>
                      <th className="px-3 py-2 text-right">F1 Score</th>
                      <th className="pl-3 py-2 text-right">Support</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-800/70">
                    {labels.map((label) => {
                      const stat = metrics.perClass?.[label];
                      const classCount = metrics.classCounts?.[label] ?? stat?.support ?? 0;
                      return (
                        <tr key={label} className="hover:bg-slate-800/30">
                          <td className="py-3 pr-3 font-semibold text-slate-100">{label}</td>
                          <td className="px-3 py-3 text-right font-mono text-slate-200">
                            {stat ? `${(stat.precision * 100).toFixed(1)}%` : '—'}
                          </td>
                          <td className="px-3 py-3 text-right font-mono text-slate-200">
                            {stat ? `${(stat.recall * 100).toFixed(1)}%` : '—'}
                          </td>
                          <td className="px-3 py-3 text-right font-mono font-semibold text-emerald-300">
                            {stat ? `${(stat.f1 * 100).toFixed(1)}%` : '—'}
                          </td>
                          <td className="pl-3 py-3 text-right font-mono text-slate-400">
                            {classCount}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>

            {/* 3x3 Confusion Matrix Heatmap */}
            <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5 xl:col-span-6">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <h2 className="text-sm font-semibold text-white">3x3 Confusion Matrix</h2>
                  <p className="mt-0.5 text-xs text-slate-400">
                    Rows = Actual Label &bull; Columns = Predicted Label
                  </p>
                </div>
                <div className="flex items-center gap-3 text-[11px] text-slate-400">
                  <span className="inline-flex items-center gap-1">
                    <span className="h-2.5 w-2.5 rounded bg-emerald-500/60" />
                    Correct
                  </span>
                  <span className="inline-flex items-center gap-1">
                    <span className="h-2.5 w-2.5 rounded bg-rose-500/50" />
                    Misclassified
                  </span>
                </div>
              </div>

              <div className="mt-4 overflow-x-auto">
                <table className="w-full border-separate border-spacing-2 text-center text-xs">
                  <thead>
                    <tr>
                      <th className="p-2 text-left text-[11px] font-medium text-slate-500">
                        Actual \ Pred
                      </th>
                      {labels.map((predLabel) => (
                        <th
                          key={predLabel}
                          className="p-2 font-mono text-[11px] font-semibold text-slate-300"
                        >
                          {predLabel}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {labels.map((actualLabel, rowIdx) => {
                      const row = metrics.confusionMatrix?.[rowIdx] ?? [];
                      const rowTotal = row.reduce((acc, val) => acc + val, 0);
                      return (
                        <tr key={actualLabel}>
                          <th className="p-2 text-left font-mono text-[11px] font-semibold text-slate-300">
                            {actualLabel}
                          </th>
                          {labels.map((predLabel, colIdx) => {
                            const count = row[colIdx] ?? 0;
                            const ratio = rowTotal > 0 ? count / rowTotal : 0;
                            const isDiagonal = rowIdx === colIdx;
                            const bgStyle = isDiagonal
                              ? {
                                  backgroundColor: `rgba(16, 185, 129, ${(0.12 + ratio * 0.55).toFixed(2)})`,
                                  borderColor: 'rgba(16, 185, 129, 0.45)',
                                }
                              : count > 0
                                ? {
                                    backgroundColor: `rgba(244, 63, 94, ${(0.14 + ratio * 0.55).toFixed(2)})`,
                                    borderColor: 'rgba(244, 63, 94, 0.45)',
                                  }
                                : {
                                    backgroundColor: 'rgba(15, 23, 42, 0.65)',
                                    borderColor: 'rgba(30, 41, 59, 0.9)',
                                  };

                            return (
                              <td
                                key={`${actualLabel}-${predLabel}`}
                                style={bgStyle}
                                title={`Actual ${actualLabel} → Predicted ${predLabel}: ${count} (${(
                                  ratio * 100
                                ).toFixed(1)}%)`}
                                className="rounded-xl border p-3 transition hover:scale-[1.02]"
                              >
                                <div className="font-mono text-base font-bold text-white">
                                  {count}
                                </div>
                                <div className="font-mono text-[10px] text-slate-300/85">
                                  {(ratio * 100).toFixed(0)}%
                                </div>
                              </td>
                            );
                          })}
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
          </div>

          {/* Model Version History */}
          <div className="rounded-2xl border border-slate-800 bg-slate-900/75 p-5">
            <div className="flex items-center gap-2">
              <History className="h-4 w-4 text-indigo-400" />
              <h2 className="text-sm font-semibold text-white">Model Training History</h2>
            </div>

            {metrics.history.length === 0 ? (
              <p className="mt-3 text-xs text-slate-400">No training history snapshots recorded yet.</p>
            ) : (
              <div className="mt-4 overflow-x-auto">
                <table className="w-full text-left text-xs">
                  <thead>
                    <tr className="border-b border-slate-800 text-[11px] uppercase tracking-wider text-slate-400">
                      <th className="py-2 pr-3">Version</th>
                      <th className="px-3 py-2 text-right">Samples</th>
                      <th className="px-3 py-2 text-right">Accuracy</th>
                      <th className="px-3 py-2 text-right">Macro-F1</th>
                      <th className="pl-3 py-2 text-right">Trained At</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-800/70">
                    {metrics.history.map((item) => (
                      <tr key={item.modelVersion} className="hover:bg-slate-800/30">
                        <td className="py-2.5 pr-3 font-mono font-semibold text-indigo-300">
                          {item.modelVersion}
                          {item.modelVersion === metrics.modelVersion && (
                            <span className="ml-2 rounded bg-emerald-500/15 px-1.5 py-0.5 text-[10px] text-emerald-300">
                              Active
                            </span>
                          )}
                        </td>
                        <td className="px-3 py-2.5 text-right font-mono text-slate-200">
                          {item.totalSamples}
                        </td>
                        <td className="px-3 py-2.5 text-right font-mono text-slate-200">
                          {(item.accuracy * 100).toFixed(1)}%
                        </td>
                        <td className="px-3 py-2.5 text-right font-mono text-emerald-300">
                          {(item.macroF1 * 100).toFixed(1)}%
                        </td>
                        <td className="pl-3 py-2.5 text-right text-slate-400">
                          {formatTimestamp(item.trainedAtUtc)}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </>
      )}
    </div>
  );
}
