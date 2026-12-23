using GlyphLedger.Api.Hubs;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Documents;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

/// <summary>Everything a reviewer changes on a document: text, fields, type and the edit lock.</summary>
[Route("api/documents/{id:guid}")]
public sealed class DocumentEditingController(
    GlyphLedgerDbContext db,
    IAiEngineClient aiClient,
    IDocumentLockTracker lockTracker,
    DocumentTextService textService,
    IHubContext<DocumentLockHub> hubContext,
    ILogger<DocumentEditingController> logger) : ApiControllerBase(db, lockTracker)
{
    private const int MaxFieldLength = 500;

    [HttpPut("lines")]
    public async Task<ActionResult<DocumentDetailDto>> UpdateLines(
        Guid id,
        [FromBody] UpdateDocumentLinesRequest request,
        CancellationToken ct)
    {
        var (doc, problem) = await LoadForEditingAsync(id, ct);
        if (doc is null)
        {
            return problem!;
        }

        if (request.Lines is null)
        {
            return BadRequest(new { message = "Lines payload is required." });
        }

        var lines = doc.Lines.ToDictionary(l => l.Id);
        foreach (var item in request.Lines)
        {
            if (lines.TryGetValue(item.Id, out var line))
            {
                DocumentTextService.SetText(line, item.Text);
            }
        }

        try
        {
            await textService.ReclassifyAsync(doc, ct);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Re-classifying document {DocumentId} failed.", id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "AI engine failed while classifying updated text."
            });
        }

        return Ok(await SaveAndPublishAsync(doc, ct));
    }

    [HttpPut("fields")]
    public async Task<ActionResult<DocumentDetailDto>> UpdateFields(
        Guid id,
        [FromBody] UpdateFieldsRequest request,
        CancellationToken ct)
    {
        var (doc, problem) = await LoadForEditingAsync(id, ct);
        if (doc is null)
        {
            return problem!;
        }

        if (request.Fields is null || request.Fields.Count == 0)
        {
            return BadRequest(new { message = "At least one field is required." });
        }

        var corrections = DocumentPipelineMapper.ReadFieldCorrections(doc);
        foreach (var (name, value) in request.Fields)
        {
            if (!DocumentPipelineMapper.IsEditableField(doc, name))
            {
                return BadRequest(new { message = $"The field '{name}' cannot be edited." });
            }

            if (value is null)
            {
                corrections.Remove(name);
            }
            else if (value.Trim().Length > MaxFieldLength)
            {
                return BadRequest(new { message = $"A field can hold at most {MaxFieldLength} characters." });
            }
            else
            {
                corrections[name] = value.Trim();
            }
        }

        doc.FieldCorrectionsJson = System.Text.Json.JsonSerializer.Serialize(corrections);
        doc.UpdatedAtUtc = DateTime.UtcNow;
        return Ok(await SaveAndPublishAsync(doc, ct));
    }

    [HttpPost("confirm-type")]
    public async Task<ActionResult<ConfirmTypeResponse>> ConfirmType(
        Guid id,
        [FromBody] ConfirmDocumentTypeRequest request,
        CancellationToken ct)
    {
        if (!Enum.IsDefined(request.ConfirmedType) || request.ConfirmedType == DocumentCategory.Unknown)
        {
            return BadRequest(new { message = "ConfirmedType must be IdCard, Document, or Form." });
        }

        var (doc, problem) = await LoadForEditingAsync(id, ct);
        if (doc is null)
        {
            return problem!;
        }

        ActiveLearningResultDto activeLearningResult;
        try
        {
            activeLearningResult = await aiClient.AddActiveLearningSampleAsync(
                string.Join("\n", DocumentTextService.OrderedText(doc)),
                request.ConfirmedType,
                doc.HasFace,
                autoRetrain: true,
                source: CurrentUserId.ToString(),
                ct);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Submitting the training sample for document {DocumentId} failed.", id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "AI engine failed while recording active learning sample."
            });
        }

        doc.ConfirmedType = request.ConfirmedType;
        doc.IsConfirmed = true;
        if (activeLearningResult.Retrained && !string.IsNullOrWhiteSpace(activeLearningResult.ModelVersion))
        {
            doc.ModelVersion = activeLearningResult.ModelVersion;
        }

        doc.UpdatedAtUtc = DateTime.UtcNow;
        return Ok(new ConfirmTypeResponse(await SaveAndPublishAsync(doc, ct), activeLearningResult));
    }

    [HttpPost("lock")]
    public async Task<ActionResult<LockStateDto>> AcquireLock(Guid id, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await Db.Documents.AccessibleTo(user.Id).SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var (acquired, state) = LockTracker.TryAcquireLock(id, user.Id, user.Username, $"rest:{user.Id}");
        if (!acquired)
        {
            return Conflict(state);
        }

        doc.LockedByUserId = user.Id;
        doc.LockAcquiredAtUtc = state.AcquiredAtUtc;
        await Db.SaveChangesAsync(ct);

        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("LockUpdated", state, ct);

        return Ok(state);
    }

    [HttpPost("unlock")]
    public async Task<ActionResult<LockStateDto>> ReleaseLock(Guid id, CancellationToken ct)
    {
        var user = await GetCurrentUserAsync(ct);
        if (user is null)
        {
            return Unauthorized();
        }

        var doc = await Db.Documents.AccessibleTo(user.Id).SingleOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null)
        {
            return NotFound();
        }

        var current = LockTracker.GetLockState(id);
        if (current.IsLocked && current.LockedByUserId != user.Id)
        {
            return Conflict(current);
        }

        var state = LockTracker.ReleaseLock(id, user.Id);
        if (!state.IsLocked)
        {
            doc.LockedByUserId = null;
            doc.LockAcquiredAtUtc = null;
            await Db.SaveChangesAsync(ct);
        }

        await hubContext.Clients.Group(DocumentLockHub.GroupName(id))
            .SendAsync("LockUpdated", state, ct);

        return Ok(state);
    }

    private async Task<DocumentDetailDto> SaveAndPublishAsync(Document doc, CancellationToken ct)
    {
        await Db.SaveChangesAsync(ct);
        var detail = DocumentPipelineMapper.ToDetailDto(doc, LockTracker);
        await hubContext.Clients.Group(DocumentLockHub.GroupName(doc.Id)).SendAsync("DocumentUpdated", detail, ct);
        return detail;
    }
}
