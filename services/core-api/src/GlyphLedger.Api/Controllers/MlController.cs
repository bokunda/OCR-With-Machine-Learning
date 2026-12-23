using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GlyphLedger.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/ml")]
public sealed class MlController(
    IAiEngineClient aiClient,
    ILogger<MlController> logger) : ControllerBase
{
    [HttpGet("metrics")]
    public async Task<ActionResult<ModelMetricsDto>> GetMetrics(CancellationToken ct)
    {
        try
        {
            var metrics = await aiClient.GetMetricsAsync(ct);
            return Ok(metrics);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Failed to retrieve ML metrics from AI engine.");
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "AI engine metrics unavailable." });
        }
    }

    [HttpPost("retrain")]
    [EnableRateLimiting(RateLimitPolicies.Retrain)]
    public async Task<ActionResult<ModelMetricsDto>> Retrain(CancellationToken ct)
    {
        try
        {
            var metrics = await aiClient.TriggerRetrainAsync(ct);
            return Ok(metrics);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Failed to trigger ML retrain on AI engine.");
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "AI engine retrain failed." });
        }
    }
}
