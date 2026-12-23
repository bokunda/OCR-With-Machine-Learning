namespace GlyphLedger.Infrastructure.Auth;

public static class PasswordRules
{
    private const int MinLength = 8;

    /// <returns>What is wrong with the password, or null when it can be used.</returns>
    public static string? FindProblem(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinLength
            ? $"Password must be at least {MinLength} characters long."
            : null;
}
