import { useEffect, useState } from 'react';
import { CheckCircle2, Cpu, Sparkles } from 'lucide-react';
import { CategoryBadge, ConfidencePill } from '../common/CategoryBadge';
import type {
  ActiveLearningResultDto,
  ConfirmedDocumentCategory,
  DocumentCategory,
  ExplainabilityDto,
} from '../../types/api';

interface ClassificationCardProps {
  predictedType: DocumentCategory;
  confirmedType: DocumentCategory | null;
  isConfirmed: boolean;
  confidence: number;
  probabilities: Record<string, number>;
  explainability: ExplainabilityDto;
  modelVersion: string;
  disabled: boolean;
  confirming?: boolean;
  activeLearningResult?: ActiveLearningResultDto | null;
  onConfirmType: (confirmedType: ConfirmedDocumentCategory) => void | Promise<void>;
}

const TARGET_CLASSES: Array<{
  key: ConfirmedDocumentCategory;
  label: string;
  barClass: string;
}> = [
  { key: 'IdCard', label: 'ID Card', barClass: 'bg-indigo-500' },
  { key: 'Document', label: 'Document', barClass: 'bg-sky-500' },
  { key: 'Form', label: 'Form', barClass: 'bg-violet-500' },
];

function resolveDefaultChoice(
  confirmedType: DocumentCategory | null,
  predictedType: DocumentCategory,
): ConfirmedDocumentCategory {
  if (confirmedType === 'IdCard' || confirmedType === 'Document' || confirmedType === 'Form') {
    return confirmedType;
  }
  if (predictedType === 'IdCard' || predictedType === 'Document' || predictedType === 'Form') {
    return predictedType;
  }
  return 'Document';
}

export function ClassificationCard({
  predictedType,
  confirmedType,
  isConfirmed,
  confidence,
  probabilities,
  explainability,
  modelVersion,
  disabled,
  confirming = false,
  activeLearningResult,
  onConfirmType,
}: ClassificationCardProps) {
  const [selectedType, setSelectedType] = useState<ConfirmedDocumentCategory>(() =>
    resolveDefaultChoice(confirmedType, predictedType),
  );

  useEffect(() => {
    setSelectedType(resolveDefaultChoice(confirmedType, predictedType));
  }, [confirmedType, predictedType]);

  return (
    <div className="rounded-xl border border-slate-800 bg-slate-900/75 p-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2 text-xs font-medium uppercase tracking-wider text-slate-400">
            <Cpu className="h-3.5 w-3.5 text-indigo-400" />
            <span>ML Classification</span>
            <span className="rounded bg-slate-800 px-1.5 py-0.5 font-mono text-[10px] text-slate-300">
              {modelVersion}
            </span>
          </div>

          <div className="mt-2 flex flex-wrap items-center gap-2">
            <span className="text-xs text-slate-400">Predicted:</span>
            <CategoryBadge category={predictedType} />
            <ConfidencePill confidence={confidence} />

            {isConfirmed && confirmedType ? (
              <span className="inline-flex items-center gap-1 rounded-full border border-emerald-500/40 bg-emerald-500/15 px-2.5 py-0.5 text-xs font-medium text-emerald-300">
                <CheckCircle2 className="h-3.5 w-3.5" />
                Confirmed: {confirmedType}
              </span>
            ) : (
              <span className="rounded-full border border-slate-700 bg-slate-800/70 px-2.5 py-0.5 text-xs text-slate-400">
                Unconfirmed
              </span>
            )}
          </div>
        </div>
      </div>

      {/* Probability Bars */}
      <div className="mt-4 space-y-2.5">
        {TARGET_CLASSES.map(({ key, label, barClass }) => {
          const prob = probabilities?.[key] ?? 0;
          const pct = Math.max(0, Math.min(100, prob * 100));
          return (
            <div key={key} className="space-y-1">
              <div className="flex items-center justify-between text-xs">
                <span className="font-medium text-slate-300">{label}</span>
                <span className="font-mono text-slate-400">{pct.toFixed(1)}%</span>
              </div>
              <div className="h-2 w-full overflow-hidden rounded-full bg-slate-800">
                <div
                  className={`h-full rounded-full transition-all duration-300 ${barClass}`}
                  style={{ width: `${pct}%` }}
                />
              </div>
            </div>
          );
        })}
      </div>

      {/* Explainability Signals & Top Tokens */}
      {(explainability?.signals?.length > 0 || explainability?.topTokens?.length > 0) && (
        <div className="mt-4 space-y-2 border-t border-slate-800/80 pt-3">
          {explainability.signals?.length > 0 && (
            <div className="flex flex-wrap items-center gap-1.5">
              <span className="text-[11px] font-medium text-slate-400">Signals:</span>
              {explainability.signals.map((signal) => (
                <span
                  key={signal}
                  className="rounded-md border border-indigo-500/30 bg-indigo-500/10 px-2 py-0.5 font-mono text-[11px] text-indigo-200"
                >
                  {signal}
                </span>
              ))}
            </div>
          )}

          {explainability.topTokens?.length > 0 && (
            <div className="flex flex-wrap items-center gap-1.5">
              <span className="text-[11px] font-medium text-slate-400">Top tokens:</span>
              {explainability.topTokens.map((token) => (
                <span
                  key={token}
                  className="rounded-md border border-slate-700 bg-slate-800/80 px-2 py-0.5 font-mono text-[11px] text-slate-300"
                >
                  {token}
                </span>
              ))}
            </div>
          )}
        </div>
      )}

      {/* Active Learning Confirmation Bar */}
      <div className="mt-4 border-t border-slate-800/80 pt-3">
        <div className="flex flex-col gap-2 sm:flex-row sm:items-center">
          <label
            htmlFor="confirmed-document-type"
            className="text-xs font-medium text-slate-300 sm:shrink-0"
          >
            Confirmed Document Type
          </label>
          <select
            id="confirmed-document-type"
            aria-label="Confirmed Document Type"
            value={selectedType}
            disabled={disabled || confirming}
            onChange={(e) => setSelectedType(e.target.value as ConfirmedDocumentCategory)}
            className="rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100 outline-none focus:border-indigo-500 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <option value="IdCard">IdCard</option>
            <option value="Document">Document</option>
            <option value="Form">Form</option>
          </select>

          <button
            type="button"
            disabled={disabled || confirming}
            onClick={() => void onConfirmType(selectedType)}
            className="inline-flex flex-1 items-center justify-center gap-1.5 rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-semibold text-white transition hover:bg-emerald-500 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <Sparkles className="h-3.5 w-3.5" />
            <span>
              {confirming ? 'Submitting...' : 'Confirm & Feed Active Learning'}
            </span>
          </button>
        </div>

        {activeLearningResult && (
          <div
            role="status"
            className={`mt-2.5 rounded-lg border px-3 py-2 text-xs ${
              activeLearningResult.deduplicated
                ? 'border-sky-500/40 bg-sky-500/10 text-sky-200'
                : 'border-emerald-500/40 bg-emerald-500/10 text-emerald-200'
            }`}
          >
            {activeLearningResult.deduplicated ? (
              <span>
                Classification confirmed. Sample already in Active Learning pool (deduplicated) •
                Total active samples: {activeLearningResult.totalActiveSamples} (
                {activeLearningResult.modelVersion}).
              </span>
            ) : (
              <span>
                Sample accepted into Active Learning pool
                {activeLearningResult.retrained ? ' and model retrained' : ''} • Total active
                samples: {activeLearningResult.totalActiveSamples} (
                {activeLearningResult.modelVersion}).
              </span>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
