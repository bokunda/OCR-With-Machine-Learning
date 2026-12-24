using GlyphLedger.Application.DTOs;
using GlyphLedger.Application.Interfaces;
using GlyphLedger.Domain.Entities;
using GlyphLedger.Infrastructure.Persistence;
using GlyphLedger.Infrastructure.Seeding;
using Microsoft.Extensions.Options;

namespace GlyphLedger.Infrastructure.Auth;

public sealed class SessionIssuer(GlyphLedgerDbContext db, ITokenService tokenService, IOptions<JwtOptions> jwtOptions)
{
    /// <summary>Creates a new session for the user. It becomes valid when the caller saves the changes.</summary>
    public AuthResponse Stage(User user)
    {
        var (accessToken, expiresAtUtc) = tokenService.GenerateAccessToken(user);
        var rawRefreshToken = tokenService.GenerateRefreshToken();

        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = tokenService.HashToken(rawRefreshToken),
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(jwtOptions.Value.RefreshTokenDays)
        });

        return new AuthResponse(accessToken, rawRefreshToken, expiresAtUtc, ToDto(user));
    }

    public static UserDto ToDto(User user) =>
        new(user.Id, user.Username, user.Email, user.FirstName, user.LastName, DemoDataSeeder.IsDemoAccount(user));
}
