namespace GlyphLedger.Application.DTOs;

public record ActiveLearningResultDto(
    bool Accepted,
    bool Deduplicated,
    string ContentHash,
    int TotalActiveSamples,
    bool Retrained,
    string ModelVersion);

public record ConfirmTypeResponse(
    DocumentDetailDto Document,
    ActiveLearningResultDto ActiveLearning);

public record ClassMetricDto(
    double Precision,
    double Recall,
    double F1,
    int Support);

public record ModelVersionSummaryDto(
    string ModelVersion,
    int TotalSamples,
    double Accuracy,
    double MacroF1,
    string TrainedAtUtc);

public record ModelMetricsDto(
    string ModelVersion,
    int TotalSamples,
    int SeedSamples,
    int ActiveLearningSamples,
    Dictionary<string, int> ClassCounts,
    double Accuracy,
    double MacroF1,
    IReadOnlyList<string> Labels,
    Dictionary<string, ClassMetricDto> PerClass,
    IReadOnlyList<IReadOnlyList<int>> ConfusionMatrix,
    string TrainedAtUtc,
    IReadOnlyList<ModelVersionSummaryDto> History);
