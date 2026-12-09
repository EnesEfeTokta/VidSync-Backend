using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using VidSync.API.DTOs;
using VidSync.Domain.Entities;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace VidSync.API.Controllers;

[ApiController]
[Route("api/[Controller]")]
public class AuthController : ControllerBase
{
    private readonly UserManager<User> _userManager;
    private readonly IConfiguration _configuration;

    public AuthController(UserManager<User> userManager, IConfiguration configuration)
    {
        _userManager = userManager;
        _configuration = configuration;
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] UserLoginDto loginDto)
    {
        var user = await _userManager.FindByEmailAsync(loginDto.Email);
        if (user == null)
        {
            ModelState.AddModelError("Email", "Email not found.");
            return ValidationProblem(ModelState);
        }

        var result = await _userManager.CheckPasswordAsync(user, loginDto.Password);
        if (!result)
        {
            ModelState.AddModelError("Password", "Invalid password.");
            return ValidationProblem(ModelState);
        }

        var token = GenerateJwtToken(user);

        return Ok(new
        {
            Token = token,
            User = new
            {
                user.Id,
                user.FirstName,
                user.MiddleName,
                user.LastName,
                user.Email,
                user.UserName
            }
        });
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] UserRegisterDto registerDto)
    {
        var emailExists = await _userManager.FindByEmailAsync(registerDto.Email);
        if (emailExists != null)
        {
            ModelState.AddModelError("Email", "Email is already in use.");
            return ValidationProblem(ModelState);
        }

        string username = await GenerateUniqueUsernameAsync(registerDto.FirstName, registerDto.MiddleName, registerDto.LastName);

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

        var result = await _userManager.CreateAsync(user, registerDto.Password);

        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code, error.Description);
            }
            return ValidationProblem(ModelState);
        }

        var token = GenerateJwtToken(user);

        return Ok(new
        {
            Token = token,
            User = new
            {
                user.Id,
                user.FirstName,
                user.MiddleName,
                user.LastName,
                user.Email,
                user.UserName
            }
        });
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> GetCurrentUser()
    {
        var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userIdString))
        {
            ModelState.AddModelError("Token", "Token is missing the NameIdentifier claim.");
            return Unauthorized(ModelState);
        }

        if (!Guid.TryParse(userIdString, out Guid userIdGuid))
        {
            ModelState.AddModelError("Token", "Invalid user identifier format in token.");
            return BadRequest(ModelState);
        }

        var user = await _userManager.FindByIdAsync(userIdString);
        if (user == null)
        {
            ModelState.AddModelError("Token", "User not found.");
            return NotFound(ModelState);
        }

        var userDto = new
        {
            user.Id,
            user.UserName,
            user.Email,
            user.FirstName,
            user.MiddleName,
            user.LastName,
            user.CreatedAt
        };

        return Ok(userDto);
    }

    private async Task<string> GenerateUniqueUsernameAsync(string firstName, string? middleName, string? lastName)
    {
        var raw = string.Concat(firstName.Trim(), middleName?.Trim(), lastName?.Trim());
        var sanitized = new string(raw.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_').ToArray());

        if (string.IsNullOrEmpty(sanitized))
        {
            sanitized = "user";
        }

        var candidate = sanitized;
        while (await _userManager.FindByNameAsync(candidate) != null)
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            candidate = $"{sanitized}_{suffix}";
        }

        return candidate;
    }

    private string GenerateJwtToken(User user)
    {
        var Claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.UserName ?? string.Empty),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
            new Claim(ClaimTypes.Role, "User")
        };

        var jwtKey = _configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
        var durationMinutes = _configuration.GetValue<int?>("Jwt:DurationInMinutes") ?? 60;

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _configuration["Jwt:Issuer"] ?? string.Empty,
            audience: _configuration["Jwt:Audience"] ?? string.Empty,
            claims: Claims,
            expires: DateTime.UtcNow.AddMinutes(durationMinutes),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}