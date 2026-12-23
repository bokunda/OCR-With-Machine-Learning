using System.IdentityModel.Tokens.Jwt;
using System.Net.Mail;
using System.Security.Claims;
using GlyphLedger.Api.RateLimiting;
using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Auth;
using GlyphLedger.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace GlyphLedger.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
    GlyphLedgerDbContext db,
    IPasswordHasher<User> passwordHasher,
    ITokenService tokenService,
    SessionIssuer sessions) : ControllerBase
{
    [HttpPost("register")]
    [EnableRateLimiting(RateLimitPolicies.Register)]
    [AllowAnonymous]
    public async Task<ActionResult<AuthResponse>> Register(
        [FromBody] RegisterRequest request,
        CancellationToken ct)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        var email = request.Email?.Trim() ?? string.Empty;
        var firstName = request.FirstName?.Trim() ?? string.Empty;
        var lastName = request.LastName?.Trim() ?? string.Empty;

        if (username.Length is < 3 or > 40)
        {
            return BadRequest(ApiErrors.UsernameLength);
        }

        // '@' is reserved for emails: login accepts either, so a username must never look like one.
        if (username.Contains('@'))
        {
            return BadRequest(ApiErrors.UsernameAt);
        }

        if (firstName.Length > 100 || lastName.Length > 100)
        {
            return BadRequest(ApiErrors.NameTooLong);
        }

        if (email.Length > 256 || !IsValidEmail(email))
        {
            return BadRequest(ApiErrors.EmailInvalid);
        }

        if (PasswordRules.FindProblem(request.Password) is { } weakness)
        {
            return BadRequest(weakness);
        }

        var normalizedUsername = username.ToLowerInvariant();
        var normalizedEmail = email.ToLowerInvariant();

        var exists = await db.Users.AnyAsync(
            u => u.Username.ToLower() == normalizedUsername || u.Email.ToLower() == normalizedEmail,
            ct);

        if (exists)
        {
            return Conflict(ApiErrors.AccountExists);
        }

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = username,
            Email = email,
            FirstName = firstName,
            LastName = lastName,
            CreatedAtUtc = DateTime.UtcNow
        };
        user.PasswordHash = passwordHasher.HashPassword(user, request.Password);

        db.Users.Add(user);
        var authResponse = sessions.Stage(user);
        await db.SaveChangesAsync(ct);

        return Ok(authResponse);
    }

    [HttpPost("login")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [AllowAnonymous]
    public async Task<ActionResult<AuthResponse>> Login(
        [FromBody] LoginRequest request,
        CancellationToken ct)
    {
        var identifier = request.UsernameOrEmail?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrEmpty(request.Password))
        {
            return Unauthorized(ApiErrors.InvalidCredentials);
        }

        var normalized = identifier.ToLowerInvariant();
        var user = normalized.Contains('@')
            ? await db.Users.SingleOrDefaultAsync(u => u.Email.ToLower() == normalized, ct)
            : await db.Users.SingleOrDefaultAsync(u => u.Username.ToLower() == normalized, ct);

        if (user is null)
        {
            return Unauthorized(ApiErrors.InvalidCredentials);
        }

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed)
        {
            return Unauthorized(ApiErrors.InvalidCredentials);
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = passwordHasher.HashPassword(user, request.Password);
        }

        var authResponse = sessions.Stage(user);
        await db.SaveChangesAsync(ct);

        return Ok(authResponse);
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ActionResult<AuthResponse>> Refresh(
        [FromBody] RefreshRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Unauthorized(ApiErrors.InvalidRefreshToken);
        }

        var tokenHash = tokenService.HashToken(request.RefreshToken);
        var existing = await db.RefreshTokens
            .Include(rt => rt.User)
            .SingleOrDefaultAsync(rt => rt.TokenHash == tokenHash, ct);

        if (existing is null ||
            existing.RevokedAtUtc is not null ||
            existing.ExpiresAtUtc <= DateTime.UtcNow ||
            existing.User is null)
        {
            return Unauthorized(ApiErrors.InvalidRefreshToken);
        }

        existing.RevokedAtUtc = DateTime.UtcNow;
        var authResponse = sessions.Stage(existing.User);
        await db.SaveChangesAsync(ct);

        return Ok(authResponse);
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(
        [FromBody] RefreshRequest request,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            var tokenHash = tokenService.HashToken(request.RefreshToken);
            var existing = await db.RefreshTokens
                .SingleOrDefaultAsync(rt => rt.TokenHash == tokenHash && rt.RevokedAtUtc == null, ct);

            if (existing is not null)
            {
                existing.RevokedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }

        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<ActionResult<UserDto>> Me(CancellationToken ct)
    {
        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (!Guid.TryParse(rawUserId, out var userId))
        {
            return Unauthorized();
        }

        var user = await db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, ct);

        if (user is null)
        {
            return Unauthorized();
        }

        return Ok(SessionIssuer.ToDto(user));
    }

    private static bool IsValidEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        if (!MailAddress.TryCreate(email, out var address))
        {
            return false;
        }

        return string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase)
            && address.Host.Contains('.');
    }
}
