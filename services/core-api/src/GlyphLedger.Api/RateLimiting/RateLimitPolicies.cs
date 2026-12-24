using GlyphLedger.Application.DTOs;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace GlyphLedger.Api.RateLimiting;

/// <summary>
/// Request limits for a deployment anyone can reach. Sign-in limits count per address, the rest per account.
/// Each can be overridden with RateLimits:&lt;policy&gt;.
/// </summary>
public static class RateLimitPolicies
{
    public const string Login = "Login";
    public const string Register = "Register";
    public const string Upload = "Upload";
    public const string Capture = "Capture";
    public const string Retrain = "Retrain";
    public const string Sharing = "Sharing";
    public const string Integrations = "Integrations";

    public static IServiceCollection AddRequestLimits(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            Add(options, Login, permits: 10, TimeSpan.FromMinutes(1), ClientAddress);
            Add(options, Register, permits: 10, TimeSpan.FromHours(1), ClientAddress);
            Add(options, Upload, permits: 60, TimeSpan.FromMinutes(10), Account);
            Add(options, Capture, permits: 120, TimeSpan.FromMinutes(10), Account);
            Add(options, Retrain, permits: 5, TimeSpan.FromMinutes(10), Account);
            Add(options, Sharing, permits: 20, TimeSpan.FromMinutes(10), Account);
            Add(options, Integrations, permits: 20, TimeSpan.FromMinutes(10), Account);

            options.OnRejected = async (context, ct) =>
            {
                var response = context.HttpContext.Response;
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                }

                await response.WriteAsJsonAsync(ApiErrors.TooManyRequests, ct);
            };
        });

    private static void Add(
        RateLimiterOptions options,
        string policy,
        int permits,
        TimeSpan window,
        Func<HttpContext, string> partitionKey) =>
        options.AddPolicy(policy, context =>
        {
            var configured = context.RequestServices.GetRequiredService<IConfiguration>()
                .GetValue($"RateLimits:{policy}", permits);
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey(context),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = configured, Window = window });
        });

    private static string ClientAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static string Account(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? context.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? ClientAddress(context);
}
