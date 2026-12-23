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
using Microsoft.Extensions.Options;

namespace GlyphLedger.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
    GlyphLedgerDbContext db,
    IPasswordHasher<User> passwordHasher,
    ITokenService tokenService,
    IOptions<JwtOptions> jwtOptions) : ControllerBase
{
    private readonly JwtOptions _jwtOptions = jwtOptions.Value;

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
            return BadRequest(new { message = "Username must be between 3 and 40 characters." });
        }

        // '@' is reserved for emails: login accepts either, so a username must never look like one.
        if (username.Contains('@'))
        {
            return BadRequest(new { message = "Username cannot contain '@'." });
        }

        if (firstName.Length > 100 || lastName.Length > 100)
        {
            return BadRequest(new { message = "First and last name must be at most 100 characters." });
        }

        if (email.Length > 256 || !IsValidEmail(email))
        {
            return BadRequest(new { message = "A valid email address is required." });
        }

        if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 8)
        {
            return BadRequest(new { message = "Password must be at least 8 characters long." });
        }

        var normalizedUsername = username.ToLowerInvariant();
        var normalizedEmail = email.ToLowerInvariant();

        var exists = await db.Users.AnyAsync(
            u => u.Username.ToLower() == normalizedUsername || u.Email.ToLower() == normalizedEmail,
            ct);

        if (exists)
        {
            return Conflict(new { message = "Username or email already exists." });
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
        var authResponse = IssueTokensAndStageRefresh(user);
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
            return Unauthorized(new { message = "Invalid credentials." });
        }

        var normalized = identifier.ToLowerInvariant();
        var user = normalized.Contains('@')
            ? await db.Users.SingleOrDefaultAsync(u => u.Email.ToLower() == normalized, ct)
            : await db.Users.SingleOrDefaultAsync(u => u.Username.ToLower() == normalized, ct);

        if (user is null)
        {
            return Unauthorized(new { message = "Invalid credentials." });
        }

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed)
        {
            return Unauthorized(new { message = "Invalid credentials." });
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = passwordHasher.HashPassword(user, request.Password);
        }

        var authResponse = IssueTokensAndStageRefresh(user);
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
            return Unauthorized(new { message = "Invalid or expired refresh token." });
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
            return Unauthorized(new { message = "Invalid or expired refresh token." });
        }

        existing.RevokedAtUtc = DateTime.UtcNow;
        var authResponse = IssueTokensAndStageRefresh(existing.User);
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

        return Ok(ToUserDto(user));
    }

    private AuthResponse IssueTokensAndStageRefresh(User user)
    {
        var (accessToken, expiresAtUtc) = tokenService.GenerateAccessToken(user);
        var rawRefreshToken = tokenService.GenerateRefreshToken();

        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = tokenService.HashToken(rawRefreshToken),
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(_jwtOptions.RefreshTokenDays)
        });

        return new AuthResponse(accessToken, rawRefreshToken, expiresAtUtc, ToUserDto(user));
    }

    private static UserDto ToUserDto(User user) =>
        new(user.Id, user.Username, user.Email, user.FirstName, user.LastName);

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
