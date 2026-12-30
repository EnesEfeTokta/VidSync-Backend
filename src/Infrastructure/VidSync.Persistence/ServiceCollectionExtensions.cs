using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using VidSync.Domain.Entities;
using System.Security.Claims;
using VidSync.Domain.Interfaces;
using VidSync.Persistence.Configurations;
using VidSync.Persistence.Services;
using VidSync.Persistence.Services.AiService;
using VidSync.Persistence.Services.AiService.Clients;
using VidSync.Persistence.Services.System;

namespace VidSync.Persistence;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        // PostgreSQL DbContext
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

        // Redis (resilient connection with retry)
        var redisConnStr = configuration.GetConnectionString("Redis")
            ?? throw new InvalidOperationException("Redis connection string is not configured.");
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(redisConnStr);
            options.AbortOnConnectFail = false;
            options.ConnectRetry = 5;
            options.ReconnectRetryPolicy = new ExponentialRetry(1000, 10000);
            return ConnectionMultiplexer.Connect(options);
        });

        // Ayar (Settings) sınıflarını yapılandırma
        services.Configure<CryptoSettings>(configuration.GetSection("CryptoSettings") ?? throw new InvalidOperationException("CryptoSettings section is missing in configuration."));
        services.Configure<EmailSettings>(configuration.GetSection("SMTP") ?? throw new InvalidOperationException("SMTP section is missing in configuration."));

        // Uygulama servisleri
        services.AddScoped<ICryptoService, AesCryptoService>();
        services.AddScoped<IEmailService, SmtpEmailService>();
        services.AddScoped<IConversationSummarizationService, ConversationSummarizationService>();
        services.AddSingleton<IServerStatsService, ServerStatsService>();

        // AI Service için HttpClient Factory
        var rawAiUrl = configuration["AiService:BaseUrl"];
        if (string.IsNullOrWhiteSpace(rawAiUrl) || !Uri.TryCreate(rawAiUrl, UriKind.Absolute, out var aiBaseUrl))
        {
            throw new InvalidOperationException("AiService:BaseUrl is missing or not a valid absolute URI.");
        }

        services.AddHttpClient<IAiServiceClient, AiServiceClient>(client =>
        {
            client.BaseAddress = aiBaseUrl;
            client.Timeout = TimeSpan.FromSeconds(120);
        });
        services.AddHttpClient<ISpeechToTextService, AiSpeechToTextClient>(client =>
        {
            client.BaseAddress = aiBaseUrl;
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        // Ollama Model Yönetimi
        var rawOllamaUrl = configuration["Ollama:BaseUrl"];
        var ollamaBaseUrl = !string.IsNullOrWhiteSpace(rawOllamaUrl) && Uri.TryCreate(rawOllamaUrl, UriKind.Absolute, out var parsedOllamaUri)
            ? parsedOllamaUri
            : new Uri("http://host.docker.internal:11434");

        services.AddHttpClient<IOllamaService, OllamaService>(client =>
        {
            client.BaseAddress = ollamaBaseUrl;
            client.Timeout = Timeout.InfiniteTimeSpan; // Model indirme stream'i uzun sürebilir
        });

        return services;
    }

    // Identity, JWT ve Yetkilendirme ile ilgili tüm servisler
    public static IServiceCollection AddIdentityServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityCore<User>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequireUppercase = true;
            options.Password.RequiredLength = 8;
            options.Password.RequiredUniqueChars = 1;
        })
        .AddRoles<IdentityRole<Guid>>()
        .AddEntityFrameworkStores<AppDbContext>();

        var jwtKey = configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(jwtKey))
        {
            throw new InvalidOperationException("Jwt:Key is not configured.");
        }

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = configuration["Jwt:Issuer"],
                ValidateAudience = true,
                ValidAudience = configuration["Jwt:Audience"],
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
                NameClaimType = ClaimTypes.NameIdentifier
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;
                    if (!string.IsNullOrEmpty(accessToken) &&
                        (path.StartsWithSegments("/communicationhub") ||
                         path.StartsWithSegments("/transcriptionhub") ||
                         path.StartsWithSegments("/systemhub")))
                    {
                        context.Token = accessToken;
                    }
                    return Task.CompletedTask;
                }
            };
        });

        services.AddAuthorization();

        return services;
    }
}