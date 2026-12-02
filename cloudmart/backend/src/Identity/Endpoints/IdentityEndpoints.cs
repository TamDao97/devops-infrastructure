using CloudMart.BuildingBlocks.Security;
using CloudMart.Identity.Contracts;
using CloudMart.Identity.Data;
using CloudMart.Identity.Models;
using CloudMart.Identity.Services;

namespace CloudMart.Identity.Endpoints;

public static class IdentityEndpoints
{
    public static WebApplication MapIdentityEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/login", async (
            LoginRequest request,
            UserRepository users,
            TokenService tokens,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["credentials"] = ["Email and password are required."]
                });
            }

            var user = await users.FindByEmailAsync(request.Email, cancellationToken);
            if (user is null || !user.IsActive || !BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
            {
                return Results.Problem(
                    title: "Invalid credentials",
                    detail: "Email or password is incorrect.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            return Results.Ok(tokens.CreateAuthResponse(user));
        });

        auth.MapPost("/register", async (
            RegisterRequest request,
            UserRepository users,
            TokenService tokens,
            CancellationToken cancellationToken) =>
        {
            var errors = new Dictionary<string, string[]>();
            var email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            {
                errors["email"] = ["A valid email is required."];
            }

            if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
            {
                errors["password"] = ["Password must be at least 8 characters."];
            }

            if (string.IsNullOrWhiteSpace(request.DisplayName))
            {
                errors["displayName"] = ["Display name is required."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            if (await users.FindByEmailAsync(email, cancellationToken) is not null)
            {
                return Results.Problem(
                    title: "Email already registered",
                    statusCode: StatusCodes.Status409Conflict);
            }

            var user = new User
            {
                Email = email,
                DisplayName = request.DisplayName.Trim(),
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password, workFactor: 11),
                Role = "Customer"
            };

            await users.InsertAsync(user, cancellationToken);
            return Results.Created($"/api/auth/users/{user.Id}", tokens.CreateAuthResponse(user));
        });

        auth.MapGet("/me", async (
            CurrentUser currentUser,
            UserRepository users,
            CancellationToken cancellationToken) =>
        {
            if (!currentUser.IsAuthenticated || string.IsNullOrWhiteSpace(currentUser.Id))
            {
                return Results.Unauthorized();
            }

            var user = await users.FindByIdAsync(currentUser.Id, cancellationToken);
            return user is null ? Results.NotFound() : Results.Ok(TokenService.ToDto(user));
        }).RequireAuthorization();

        return app;
    }
}
