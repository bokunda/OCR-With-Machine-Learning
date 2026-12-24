using GlyphLedger.Application.DTOs;
namespace GlyphLedger.Infrastructure.Auth;

public static class PasswordRules
{
    private const int MinLength = 8;

    /// <returns>What is wrong with the password, or null when it can be used.</returns>
    public static ApiError? FindProblem(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinLength
            ? ApiErrors.PasswordLength(MinLength)
            : null;
}
