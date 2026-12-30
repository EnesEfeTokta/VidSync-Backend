using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using VidSync.API.DTOs;
using VidSync.Domain.Entities;

namespace VidSync.API.Endpoints;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/login", async (
            UserLoginDto loginDto,
            UserManager<User> userManager,
            IConfiguration configuration) =>
        {
            if (!TryValidate(loginDto, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var user = await userManager.FindByEmailAsync(loginDto.Email);
            if (user == null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Email"] = ["Email not found."]
                });
            }

            var result = await userManager.CheckPasswordAsync(user, loginDto.Password);
            if (!result)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Password"] = ["Invalid password."]
                });
            }

            var token = GenerateJwtToken(user, configuration);

            return Results.Ok(new
            {
                Token = token,
                User = new
                {
                    user.Id,
                    user.FirstName,
                    user.MiddleName,
                    user.LastName,
                    user.Email,
                    user.UserName,
                    ProfilePicture = user.ProfilePictureUrl ?? string.Empty
                }
            });
        });

        group.MapPost("/register", async (
            UserRegisterDto registerDto,
            UserManager<User> userManager,
            IConfiguration configuration) =>
        {
            if (!TryValidate(registerDto, out var errors))
            {
                return Results.ValidationProblem(errors);
            }

            var emailExists = await userManager.FindByEmailAsync(registerDto.Email);
            if (emailExists != null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Email"] = ["Email is already in use."]
                });
            }

            string username = await GenerateUniqueUsernameAsync(
                userManager,
                registerDto.FirstName,
                registerDto.MiddleName,
                registerDto.LastName);

            var user = new User
            {
                UserName = username,
                Email = registerDto.Email,
                FirstName = registerDto.FirstName.Trim(),
                MiddleName = registerDto.MiddleName?.Trim() ?? string.Empty,
                LastName = registerDto.LastName?.Trim() ?? string.Empty,
                SecurityStamp = Guid.NewGuid().ToString(),
                CreatedAt = DateTime.UtcNow
            };

            var result = await userManager.CreateAsync(user, registerDto.Password);
            if (!result.Succeeded)
            {
                var identityErrors = result.Errors
                    .GroupBy(e => e.Code)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
                return Results.ValidationProblem(identityErrors);
            }

            var token = GenerateJwtToken(user, configuration);

            return Results.Ok(new
            {
                Token = token,
                User = new
                {
                    user.Id,
                    user.FirstName,
                    user.MiddleName,
                    user.LastName,
                    user.Email,
                    user.UserName,
                    ProfilePicture = user.ProfilePictureUrl ?? string.Empty
                }
            });
        });

        group.MapGet("/me", async (
            ClaimsPrincipal userPrincipal,
            UserManager<User> userManager) =>
        {
            var userIdString = userPrincipal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdString))
            {
                return Results.Unauthorized();
            }

            if (!Guid.TryParse(userIdString, out _))
            {
                return Results.BadRequest(new { message = "Invalid user identifier format in token." });
            }

            var user = await userManager.FindByIdAsync(userIdString);
            if (user == null)
            {
                return Results.NotFound(new { message = "User not found." });
            }

            return Results.Ok(new
            {
                user.Id,
                user.UserName,
                user.Email,
                user.FirstName,
                user.MiddleName,
                user.LastName,
                ProfilePicture = user.ProfilePictureUrl ?? string.Empty,
                user.CreatedAt
            });
        }).RequireAuthorization();

        return app;
    }

    private static async Task<string> GenerateUniqueUsernameAsync(
        UserManager<User> userManager,
        string firstName,
        string? middleName,
        string? lastName)
    {
        var raw = string.Concat(firstName.Trim(), middleName?.Trim(), lastName?.Trim());
        var sanitized = new string(raw.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_').ToArray());

        if (string.IsNullOrEmpty(sanitized))
        {
            sanitized = "user";
        }

        var candidate = sanitized;
        while (await userManager.FindByNameAsync(candidate) != null)
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            candidate = $"{sanitized}_{suffix}";
        }

        return candidate;
    }

    private static string GenerateJwtToken(User user, IConfiguration configuration)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.UserName ?? string.Empty),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
            new Claim(ClaimTypes.Role, "User")
        };

        var jwtKey = configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
        var durationMinutes = configuration.GetValue<int?>("Jwt:DurationInMinutes") ?? 60;

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"] ?? string.Empty,
            audience: configuration["Jwt:Audience"] ?? string.Empty,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(durationMinutes),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static bool TryValidate<T>(T model, out Dictionary<string, string[]> errors) where T : notnull
    {
        var results = new List<ValidationResult>();
        var context = new ValidationContext(model);
        var isValid = Validator.TryValidateObject(model, context, results, validateAllProperties: true);

        errors = results
            .SelectMany(r => (r.MemberNames.Any() ? r.MemberNames : ["General"]).Select(m => (Member: m, Error: r.ErrorMessage ?? "Invalid value")))
            .GroupBy(x => x.Member)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Error).ToArray());

        return isValid;
    }
}
