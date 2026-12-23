using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace GlyphLedger.Infrastructure.Ai;

/// <summary>
/// Typed HTTP client communicating with the Python FastAPI ai-engine service using snake_case contracts.
/// </summary>
public sealed class AiEngineHttpClient(
    HttpClient httpClient,
    ILogger<AiEngineHttpClient> logger) : IAiEngineClient
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<AiAnalyzeResult> AnalyzeDocumentAsync(
        Stream fileStream,
        string fileName,
        string languageHint,
        DocumentCategory? confirmedType,
        CancellationToken ct)
    {
        if (fileStream.CanSeek)
        {
            fileStream.Position = 0;
        }

        using var form = new MultipartFormDataContent();
        using var fileContent = new StreamContent(new NonClosingStream(fileStream));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", fileName);
        form.Add(new StringContent(string.IsNullOrWhiteSpace(languageHint) ? "auto" : languageHint), "language_hint");
        if (confirmedType is { } category)
        {
            form.Add(new StringContent(category.ToString()), "category");
        }

        var payload = await SendAsync<WireAnalyzeResponse>(
            () => httpClient.PostAsync("v1/analyze", form, ct),
            "POST v1/analyze",
            ct);

        return new AiAnalyzeResult(
            PageCount: payload.PageCount,
            Pages: payload.Pages.Select(p => new AiPageResult(
                PageNumber: p.PageNumber,
                Width: p.Width,
                Height: p.Height,
                RenderedPngBase64: p.RenderedPngBase64,
                Lines: p.Lines.Select(l => new AiOcrLineResult(
                    LineIndex: l.LineIndex,
                    Text: l.Text,
                    Confidence: l.Confidence,
                    Bbox: ToBoundingBox(l.Bbox))).ToList(),
                Faces: p.Faces.Select(ToBoundingBox).ToList(),
                Codes: p.Codes?.Select(c => new AiCodeResult(
                    c.Format, c.Text, c.Kind, c.Fields, c.Problems, ToBoundingBox(c.Bbox))).ToList(),
                Tables: p.Tables?.Select(t => new DocumentTableDto(ToBoundingBox(t.Bbox), t.Rows)).ToList())).ToList(),
            FullText: payload.FullText,
            HasFace: payload.HasFace,
            FaceCount: payload.FaceCount,
            Classification: ToClassification(payload.Classification),
            ExtractedFields: payload.ExtractedFields.ValueKind == JsonValueKind.Undefined
                ? JsonSerializer.SerializeToElement(new { })
                : payload.ExtractedFields,
            OcrEngineUsed: payload.OcrEngineUsed);
    }

    public async Task<AiClassifyResult> ClassifyTextAsync(AiClassifyRequest request, CancellationToken ct)
    {
        var lines = request.Pages.SelectMany(p => p.Lines.Select(l => l.Text)).ToList();
        var wireRequest = new WireClassifyRequest(
            string.Join("\n", lines),
            lines,
            request.HasFace,
            ToWirePages(request.Pages),
            request.Codes.Select(c => new WireCode(
                c.Format, c.Text, c.Kind, c.Fields, [.. c.Problems], ToWire(c.Box))).ToList(),
            request.ConfirmedType?.ToString());
        var payload = await SendAsync<WireClassifyResponse>(
            () => httpClient.PostAsJsonAsync("v1/classify", wireRequest, WireJsonOptions, ct),
            "POST v1/classify",
            ct);

        return new AiClassifyResult(
            Classification: ToClassification(payload.Classification),
            ExtractedFields: payload.ExtractedFields.ValueKind == JsonValueKind.Undefined
                ? JsonSerializer.SerializeToElement(new { })
                : payload.ExtractedFields);
    }

    public async Task<byte[]> BuildSearchablePdfAsync(
        Stream fileStream,
        string fileName,
        IReadOnlyList<DocumentPageDto> pages,
        CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        using var fileContent = new StreamContent(new NonClosingStream(fileStream));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", fileName);
        form.Add(JsonContent.Create(ToWirePages(pages), options: WireJsonOptions), "pages", "pages.json");

        return await SendAsync(
            () => httpClient.PostAsync("v1/searchable-pdf", form, ct),
            content => content.ReadAsByteArrayAsync(ct),
            "POST v1/searchable-pdf",
            ct);
    }

    public async Task<double[][]?> FindPageCornersAsync(Stream photo, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        using var fileContent = new StreamContent(new NonClosingStream(photo));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", "photo.jpg");
        var payload = await SendAsync<WirePageCorners>(
            () => httpClient.PostAsync("v1/page-corners", form, ct),
            "POST v1/page-corners",
            ct);
        return payload.Corners;
    }

    public async Task<ActiveLearningResultDto> AddActiveLearningSampleAsync(
        string fullText,
        DocumentCategory category,
        bool hasFace,
        bool autoRetrain,
        string source,
        CancellationToken ct)
    {
        var request = new WireActiveLearningRequest(fullText, category.ToString(), hasFace, autoRetrain, source);
        var payload = await SendAsync<WireActiveLearningResult>(
            () => httpClient.PostAsJsonAsync("v1/active-learning/samples", request, WireJsonOptions, ct),
            "POST v1/active-learning/samples",
            ct);

        return new ActiveLearningResultDto(
            Accepted: payload.Accepted,
            Deduplicated: payload.Deduplicated,
            ContentHash: payload.ContentHash,
            TotalActiveSamples: payload.TotalActiveSamples,
            Retrained: payload.Retrained,
            ModelVersion: payload.ModelVersion);
    }

    public async Task RemoveActiveLearningSamplesAsync(string source, CancellationToken ct) =>
        await SendAsync<WireModelMetrics>(
            () => httpClient.DeleteAsync($"v1/active-learning/samples?source={Uri.EscapeDataString(source)}", ct),
            "DELETE v1/active-learning/samples",
            ct);

    public async Task<ModelMetricsDto> GetMetricsAsync(CancellationToken ct)
    {
        var payload = await SendAsync<WireModelMetrics>(
            () => httpClient.GetAsync("v1/metrics", ct),
            "GET v1/metrics",
            ct);

        return ToModelMetrics(payload);
    }

    public async Task<ModelMetricsDto> TriggerRetrainAsync(CancellationToken ct)
    {
        var payload = await SendAsync<WireModelMetrics>(
            () => httpClient.PostAsync("v1/train", content: null, ct),
            "POST v1/train",
            ct);

        return ToModelMetrics(payload);
    }

    /// <summary>
    /// Sends a request and reads its payload, surfacing timeouts and malformed payloads as
    /// <see cref="HttpRequestException"/> so callers handle every AI engine failure the same way.
    /// </summary>
    private Task<T> SendAsync<T>(Func<Task<HttpResponseMessage>> send, string operation, CancellationToken ct)
        where T : class =>
        SendAsync(
            send,
            async content => await content.ReadFromJsonAsync<T>(WireJsonOptions, ct)
                ?? throw new HttpRequestException($"AI engine returned an empty response for {operation}."),
            operation,
            ct);

    private async Task<T> SendAsync<T>(
        Func<Task<HttpResponseMessage>> send,
        Func<HttpContent, Task<T>> read,
        string operation,
        CancellationToken ct)
    {
        try
        {
            using var response = await send();
            await EnsureSuccessAsync(response, operation, ct);

            return await read(response.Content);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException($"AI engine call {operation} timed out.", ex);
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException($"AI engine returned a malformed response for {operation}.", ex);
        }
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        logger.LogWarning("AI engine call {Operation} failed with status {StatusCode}: {Body}", operation, (int)response.StatusCode, body);
        throw new HttpRequestException(
            $"AI engine call {operation} failed with status {(int)response.StatusCode}: {body}",
            inner: null,
            statusCode: response.StatusCode);
    }

    private static List<WireTextPage> ToWirePages(IEnumerable<DocumentPageDto> pages) => pages
        .Select(p => new WireTextPage(
            p.PageNumber,
            p.Lines.Select(l => new WireTextLine(l.Text, new WireBoundingBox(l.X1, l.Y1, l.X2, l.Y2))).ToList()))
        .ToList();

    private static WireBoundingBox ToWire(BoundingBoxDto b) => new(b.X1, b.Y1, b.X2, b.Y2);

    private static BoundingBoxDto ToBoundingBox(WireBoundingBox b) => new(b.X1, b.Y1, b.X2, b.Y2);

    private static AiClassificationResult ToClassification(WireClassification c) => new(
        PredictedCategory: c.PredictedCategory,
        Confidence: c.Confidence,
        Probabilities: c.Probabilities,
        ModelVersion: c.ModelVersion,
        Explainability: new ExplainabilityDto(c.Explainability.TopTokens, c.Explainability.Signals));

    private static ModelMetricsDto ToModelMetrics(WireModelMetrics m) => new(
        ModelVersion: m.ModelVersion,
        TotalSamples: m.TotalSamples,
        SeedSamples: m.SeedSamples,
        ActiveLearningSamples: m.ActiveLearningSamples,
        ClassCounts: m.ClassCounts,
        Accuracy: m.Accuracy,
        MacroF1: m.MacroF1,
        Labels: m.Labels,
        PerClass: m.PerClass.ToDictionary(
            kv => kv.Key,
            kv => new ClassMetricDto(kv.Value.Precision, kv.Value.Recall, kv.Value.F1, kv.Value.Support)),
        ConfusionMatrix: m.ConfusionMatrix.Select(r => (IReadOnlyList<int>)r).ToList(),
        TrainedAtUtc: m.TrainedAtUtc,
        History: m.History.Select(h => new ModelVersionSummaryDto(
            h.ModelVersion, h.TotalSamples, h.Accuracy, h.MacroF1, h.TrainedAtUtc)).ToList());

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { /* leave caller stream open */ }
    }

    private sealed record WireBoundingBox(
        [property: JsonPropertyName("x1")] double X1,
        [property: JsonPropertyName("y1")] double Y1,
        [property: JsonPropertyName("x2")] double X2,
        [property: JsonPropertyName("y2")] double Y2);

    private sealed record WireTextLine(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("bbox")] WireBoundingBox Bbox);

    private sealed record WireTextPage(
        [property: JsonPropertyName("page_number")] int PageNumber,
        [property: JsonPropertyName("lines")] List<WireTextLine> Lines);

    private sealed record WireExplainability(
        [property: JsonPropertyName("top_tokens")] List<string> TopTokens,
        [property: JsonPropertyName("signals")] List<string> Signals);

    private sealed record WireClassification(
        [property: JsonPropertyName("predicted_category")] DocumentCategory PredictedCategory,
        [property: JsonPropertyName("confidence")] double Confidence,
        [property: JsonPropertyName("probabilities")] Dictionary<string, double> Probabilities,
        [property: JsonPropertyName("model_version")] string ModelVersion,
        [property: JsonPropertyName("explainability")] WireExplainability Explainability);

    private sealed record WireOcrLine(
        [property: JsonPropertyName("line_index")] int LineIndex,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("confidence")] double Confidence,
        [property: JsonPropertyName("bbox")] WireBoundingBox Bbox);

    private sealed record WirePageAnalysis(
        [property: JsonPropertyName("page_number")] int PageNumber,
        [property: JsonPropertyName("width")] int Width,
        [property: JsonPropertyName("height")] int Height,
        [property: JsonPropertyName("rendered_png_base64")] string? RenderedPngBase64,
        [property: JsonPropertyName("lines")] List<WireOcrLine> Lines,
        [property: JsonPropertyName("faces")] List<WireBoundingBox> Faces,
        [property: JsonPropertyName("codes")] List<WireCode>? Codes,
        [property: JsonPropertyName("tables")] List<WireTable>? Tables);

    private sealed record WirePageCorners([property: JsonPropertyName("corners")] double[][]? Corners);

    private sealed record WireTable(
        [property: JsonPropertyName("bbox")] WireBoundingBox Bbox,
        [property: JsonPropertyName("rows")] List<List<List<int>>> Rows);

    private sealed record WireCode(
        [property: JsonPropertyName("format")] string Format,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("fields")] Dictionary<string, string> Fields,
        [property: JsonPropertyName("problems")] List<string> Problems,
        [property: JsonPropertyName("bbox")] WireBoundingBox Bbox);

    private sealed record WireAnalyzeResponse(
        [property: JsonPropertyName("page_count")] int PageCount,
        [property: JsonPropertyName("pages")] List<WirePageAnalysis> Pages,
        [property: JsonPropertyName("full_text")] string FullText,
        [property: JsonPropertyName("has_face")] bool HasFace,
        [property: JsonPropertyName("face_count")] int FaceCount,
        [property: JsonPropertyName("classification")] WireClassification Classification,
        [property: JsonPropertyName("extracted_fields")] JsonElement ExtractedFields,
        [property: JsonPropertyName("ocr_engine_used")] string OcrEngineUsed);

    private sealed record WireClassifyRequest(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("lines")] IReadOnlyList<string> Lines,
        [property: JsonPropertyName("has_face")] bool HasFace,
        [property: JsonPropertyName("pages")] List<WireTextPage> Pages,
        [property: JsonPropertyName("codes")] List<WireCode> Codes,
        [property: JsonPropertyName("category")] string? Category);

    private sealed record WireClassifyResponse(
        [property: JsonPropertyName("classification")] WireClassification Classification,
        [property: JsonPropertyName("extracted_fields")] JsonElement ExtractedFields);

    private sealed record WireActiveLearningRequest(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("category")] string Category,
        [property: JsonPropertyName("has_face")] bool HasFace,
        [property: JsonPropertyName("auto_retrain")] bool AutoRetrain,
        [property: JsonPropertyName("source")] string Source);

    private sealed record WireActiveLearningResult(
        [property: JsonPropertyName("accepted")] bool Accepted,
        [property: JsonPropertyName("deduplicated")] bool Deduplicated,
        [property: JsonPropertyName("content_hash")] string ContentHash,
        [property: JsonPropertyName("total_active_samples")] int TotalActiveSamples,
        [property: JsonPropertyName("retrained")] bool Retrained,
        [property: JsonPropertyName("model_version")] string ModelVersion);

    private sealed record WireClassMetric(
        [property: JsonPropertyName("precision")] double Precision,
        [property: JsonPropertyName("recall")] double Recall,
        [property: JsonPropertyName("f1")] double F1,
        [property: JsonPropertyName("support")] int Support);

    private sealed record WireModelVersionSummary(
        [property: JsonPropertyName("model_version")] string ModelVersion,
        [property: JsonPropertyName("total_samples")] int TotalSamples,
        [property: JsonPropertyName("accuracy")] double Accuracy,
        [property: JsonPropertyName("macro_f1")] double MacroF1,
        [property: JsonPropertyName("trained_at_utc")] string TrainedAtUtc);

    private sealed record WireModelMetrics(
        [property: JsonPropertyName("model_version")] string ModelVersion,
        [property: JsonPropertyName("total_samples")] int TotalSamples,
        [property: JsonPropertyName("seed_samples")] int SeedSamples,
        [property: JsonPropertyName("active_learning_samples")] int ActiveLearningSamples,
        [property: JsonPropertyName("class_counts")] Dictionary<string, int> ClassCounts,
        [property: JsonPropertyName("accuracy")] double Accuracy,
        [property: JsonPropertyName("macro_f1")] double MacroF1,
        [property: JsonPropertyName("labels")] List<string> Labels,
        [property: JsonPropertyName("per_class")] Dictionary<string, WireClassMetric> PerClass,
        [property: JsonPropertyName("confusion_matrix")] List<List<int>> ConfusionMatrix,
        [property: JsonPropertyName("trained_at_utc")] string TrainedAtUtc,
        [property: JsonPropertyName("history")] List<WireModelVersionSummary> History);
}
