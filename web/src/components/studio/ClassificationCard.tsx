import { useEffect, useState } from 'react';
import { categoryLabel } from '../common/CategoryBadge';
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
  probabilities: Record<string, number>;
  explainability: ExplainabilityDto;
  modelVersion: string;
  disabled: boolean;
  confirming?: boolean;
  activeLearningResult?: ActiveLearningResultDto | null;
  onConfirmType: (confirmedType: ConfirmedDocumentCategory) => void | Promise<void>;
}

const TARGET_CLASSES: ConfirmedDocumentCategory[] = ['IdCard', 'Document', 'Form'];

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
    <div className="px-4 py-6 sm:px-6">
      <p className="text-soft">
        {isConfirmed ? 'Confirmed by a reviewer as' : `Model ${modelVersion} reads this as`}
      </p>
      <p className="heading mt-1 text-6xl">
        {categoryLabel(isConfirmed && confirmedType ? confirmedType : predictedType)}
      </p>

      <dl className="mt-6 border-t border-rule">
        {TARGET_CLASSES.map((type) => {
          const pct = Math.max(0, Math.min(100, (probabilities?.[type] ?? 0) * 100));
          return (
            <div key={type} className="relative flex justify-between border-b border-rule px-2 py-2.5">
              <span
                aria-hidden="true"
                className="absolute inset-y-0 left-0 bg-rule/70"
                style={{ width: `${pct}%` }}
              />
              <dt className="relative font-semibold">{categoryLabel(type)}</dt>
              <dd className="relative font-mono text-sm tabular-nums">{pct.toFixed(1)}%</dd>
            </div>
          );
        })}
      </dl>

      {(explainability?.topTokens?.length > 0 || explainability?.signals?.length > 0) && (
        <div className="mt-6">
          <h3 className="font-bold">What tipped it</h3>
          <ul className="mt-2 flex flex-wrap gap-2 font-mono text-sm">
            {explainability.signals?.map((signal) => (
              <li key={signal} className="border-2 border-ink px-2 py-0.5">
                {signal}
              </li>
            ))}
            {explainability.topTokens?.map((token) => (
              <li key={token} className="border border-rule px-2 py-0.5">
                {token}
              </li>
            ))}
          </ul>
        </div>
      )}

      <div className="mt-8 border-t-2 border-ink pt-5">
        <p className="max-w-[48ch] text-soft">
          Confirming the type adds this document to the training samples, so the next model learns from it.
        </p>
        <div className="mt-3 flex flex-wrap items-end gap-5">
          <div>
            <label htmlFor="confirmed-document-type" className="block text-sm font-semibold text-soft">
              Correct type
            </label>
            <select
              id="confirmed-document-type"
              value={selectedType}
              disabled={disabled || confirming}
              onChange={(e) => setSelectedType(e.target.value as ConfirmedDocumentCategory)}
              className="field w-44 disabled:opacity-50"
            >
              {TARGET_CLASSES.map((type) => (
                <option key={type} value={type}>
                  {categoryLabel(type)}
                </option>
              ))}
            </select>
          </div>
          <button
            type="button"
            disabled={disabled || confirming}
            onClick={() => void onConfirmType(selectedType)}
            className="btn btn-solid"
          >
            {confirming ? 'Confirming…' : 'Confirm type'}
          </button>
        </div>

        {activeLearningResult && (
          <p role="status" className="notice mt-4 bg-marker/50">
            {activeLearningResult.deduplicated
              ? 'Type confirmed. This text was already among the training samples.'
              : activeLearningResult.retrained
                ? `Type confirmed and the model retrained. Now using ${activeLearningResult.modelVersion}.`
                : 'Type confirmed and added to the training samples.'}{' '}
            Confirmed samples so far: {activeLearningResult.totalActiveSamples}.
          </p>
        )}
      </div>
    </div>
  );
}
