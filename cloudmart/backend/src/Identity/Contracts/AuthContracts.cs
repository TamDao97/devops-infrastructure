namespace CloudMart.Identity.Contracts;

public sealed record LoginRequest(string Email, string Password);

public sealed record RegisterRequest(string Email, string Password, string DisplayName);

public sealed record UserDto(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    DateTime CreatedAt);

public sealed record AuthResponse(
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAt,
    UserDto User);
