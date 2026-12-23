namespace GlyphLedger.Application.DTOs;

public record RegisterRequest(
    string Username,
    string Email,
    string FirstName,
    string LastName,
    string Password);

public record LoginRequest(
    string UsernameOrEmail,
    string Password);

public record RefreshRequest(string RefreshToken);

public record UserDto(
    Guid Id,
    string Username,
    string Email,
    string FirstName,
    string LastName);

public record AuthResponse(
    string AccessToken,
    string RefreshToken,
    DateTime ExpiresAtUtc,
    UserDto User);
