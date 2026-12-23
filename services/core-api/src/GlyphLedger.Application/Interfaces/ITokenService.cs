using GlyphLedger.Domain.Entities;

namespace GlyphLedger.Application.Interfaces;

public interface ITokenService
{
    (string Token, DateTime ExpiresAtUtc) GenerateAccessToken(User user);
    string GenerateRefreshToken();
    string HashToken(string rawToken);
}
