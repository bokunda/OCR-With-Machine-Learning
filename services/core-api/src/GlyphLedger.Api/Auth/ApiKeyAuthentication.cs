using System.Security.Claims;
using System.Text.Encodings.Web;
using GlyphLedger.Infrastructure.Auth;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Api.Auth;

/// <summary>
/// Opens an endpoint to API keys. Everything without this attribute needs a signed-in person, so a leaked key cannot
/// change the account, make more keys, share folders or teach the model.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowApiKeyAttribute : AuthorizeAttribute
{
    public AllowApiKeyAttribute() =>
        AuthenticationSchemes = $"{JwtBearerDefaults.AuthenticationScheme},{ApiKeyAuthenticationHandler.Scheme}";
}

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    GlyphLedgerDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var key = Request.Headers[HeaderName].ToString();
        if (key.Length == 0)
        {
            return AuthenticateResult.NoResult();
        }

        if (!key.StartsWith(Secrets.ApiKeyPrefix, StringComparison.Ordinal) || key.Length > 100)
        {
            return AuthenticateResult.Fail("Unknown API key.");
        }

        var hash = Secrets.Hash(key);
        var stored = await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.KeyHash == hash, Context.RequestAborted);
        if (stored is null)
        {
            return AuthenticateResult.Fail("Unknown API key.");
        }

        // To the minute is enough, and spares a write for every request.
        var now = DateTime.UtcNow;
        if (stored.LastUsedAtUtc is null || stored.LastUsedAtUtc < now.AddMinutes(-1))
        {
            await db.ApiKeys
                .Where(k => k.Id == stored.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(k => k.LastUsedAtUtc, now), Context.RequestAborted);
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, stored.UserId.ToString())], Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme));
    }
}
