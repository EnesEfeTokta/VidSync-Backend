using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VidSync.Domain.Entities;

namespace VidSync.Persistence.Seed;

public static class DevDataSeeder
{
    private sealed record SeedUserSpec(string Email, string UserName, string FirstName, string LastName);

    private static readonly SeedUserSpec[] TestUsers =
    [
        new("test1@vidsync.com", "testuser1", "Ahmet", "Yilmaz"),
        new("test2@vidsync.com", "testuser2", "Ayse", "Demir"),
        new("test3@vidsync.com", "testuser3", "Mehmet", "Kaya"),
        new("test4@vidsync.com", "testuser4", "Zeynep", "Celik"),
        new("test5@vidsync.com", "testuser5", "Can", "Ozturk"),
    ];

    /// <summary>
    /// Geliştirme ve test ortamı için 5 örnek kullanıcıyı idempotent şekilde oluşturur.
    /// Production'da kapatmak için SeedTestUsers=false ortam değişkenini ayarlayın.
    /// </summary>
    public static async Task SeedTestUsersAsync(
        IServiceProvider serviceProvider,
        IConfiguration configuration,
        bool isDevelopment)
    {
        var shouldSeed = isDevelopment || configuration.GetValue("SeedTestUsers", true);
        if (!shouldSeed)
        {
            return;
        }

        var userManager = serviceProvider.GetRequiredService<UserManager<User>>();
        var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DevDataSeeder");
        var defaultPassword = configuration["SeedTestUsersPassword"] ?? "VidSync!123";

        foreach (var spec in TestUsers)
        {
            var existing = await userManager.FindByEmailAsync(spec.Email);
            if (existing != null)
            {
                continue;
            }

            var user = new User
            {
                UserName = spec.UserName,
                Email = spec.Email,
                EmailConfirmed = true,
                FirstName = spec.FirstName,
                MiddleName = string.Empty,
                LastName = spec.LastName,
                SecurityStamp = Guid.NewGuid().ToString(),
                CreatedAt = DateTime.UtcNow
            };

            var result = await userManager.CreateAsync(user, defaultPassword);
            if (result.Succeeded)
            {
                logger.LogInformation("Seeded test user: {Email}", spec.Email);
            }
            else
            {
                var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                logger.LogWarning("Failed to seed test user {Email}: {Errors}", spec.Email, errors);
            }
        }
    }
}
