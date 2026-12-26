using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ScoutAsset.Server.Application;
using ScoutAsset.Server.Application.Common.Interfaces;
using ScoutAsset.Server.Domain.Entities;
using ScoutAsset.Server.Infrastructure;
using ScoutAsset.Server.Infrastructure.Middleware;
using ScoutAsset.Server.Infrastructure.Persistence;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

// Cargar variables de entorno desde archivo .env local si existe
DotEnv.Load();

var builder = WebApplication.CreateBuilder(args);

// Validar configuración crítica de seguridad al iniciar
var jwtKey = builder.Configuration["Jwt:Key"];
var knownPlaceholders = new[]
{
    "ChangeThisSecretKeyInProductionAtLeast32Characters!",
    "ChangeThisToAStrongKeyWithAtLeast32CharactersLong!"
};
if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32 || knownPlaceholders.Contains(jwtKey))
{
    throw new InvalidOperationException(
        "Configuración inválida: 'Jwt:Key' debe definirse con al menos 32 caracteres y no puede usar valores de ejemplo.");
}

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
    });
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHttpContextAccessor();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy =>
    {
        policy.WithOrigins("https://localhost:4200", "https://127.0.0.1:4200")
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials();
    });
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseDefaultFiles();
app.MapStaticAssets();
app.UseCors("AllowAngular");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapControllers();
app.MapFallbackToFile("/index.html");

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    const int maxRetries = 12;
    for (int attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            if (app.Environment.IsDevelopment())
            {
                dbContext.Database.EnsureCreated();
            }
            else if (!await dbContext.Database.CanConnectAsync())
            {
                throw new InvalidOperationException("La base de datos aún no está disponible.");
            }
            break;
        }
        catch (Exception ex) when (attempt < maxRetries)
        {
            logger.LogWarning("Esperando a SQL Server (intento {Attempt}/{Max}): {Message}", attempt, maxRetries, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }

    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

    var roles = new[] { "ADMIN", "SUPERINTENDENTE", "JEFE_GRUPO", "CUSTODIO", "SOLICITANTE", "AUXILIAR", "DIRIGENTE" };
    foreach (var role in roles)
    {
        if (!await roleManager.RoleExistsAsync(role))
            await roleManager.CreateAsync(new IdentityRole(role));
    }

    var adminUser = builder.Configuration["AdminSeed:UserName"] ?? "admin";
    var adminEmail = builder.Configuration["AdminSeed:Email"] ?? "admin@scoutinventory.com";
    var adminPassword = builder.Configuration["AdminSeed:Password"];

    if (await userManager.FindByNameAsync(adminUser) == null)
    {
        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            app.Logger.LogWarning("AdminSeed:Password no está configurado; se omitió la creación automática del usuario administrador.");
        }
        else
        {
            var admin = new IdentityUser { UserName = adminUser, Email = adminEmail };
            var createResult = await userManager.CreateAsync(admin, adminPassword);
            if (createResult.Succeeded)
            {
                await userManager.AddToRoleAsync(admin, "ADMIN");

                var profile = new UserProfile
                {
                    UserId = admin.Id,
                    CI = "1700000001",
                    Nombres = "Administrador",
                    Apellidos = "del Sistema",
                    Telefono = "0999999999",
                    IsActive = true
                };
                dbContext.UserProfiles.Add(profile);
                await dbContext.SaveChangesAsync();
            }
        }
    }

    if (!await dbContext.Categories.AnyAsync())
    {
        dbContext.Categories.AddRange(
            new Category { Name = "Mobiliario", Prefix = "MOB", Description = "Muebles y enseres" },
            new Category { Name = "Tecnología", Prefix = "TEC", Description = "Equipos tecnológicos" },
            new Category { Name = "Campamento", Prefix = "CAM", Description = "Equipo de campamento" },
            new Category { Name = "Material Scout", Prefix = "SCOUT", Description = "Material scout" },
            new Category { Name = "Documentación", Prefix = "DOC", Description = "Documentos institucionales" },
            new Category { Name = "Limpieza", Prefix = "LIM", Description = "Artículos de limpieza" },
            new Category { Name = "Recreación", Prefix = "REC", Description = "Artículos de recreación" }
        );
        await dbContext.SaveChangesAsync();
    }

    if (!await dbContext.Locations.AnyAsync())
    {
        dbContext.Locations.AddRange(
            new Location { Name = "Oficina Principal", Description = "Oficina institucional" },
            new Location { Name = "Bodega", Description = "Bodega de almacenamiento" },
            new Location { Name = "Sala de Reuniones", Description = "Sala de reuniones" }
        );
        await dbContext.SaveChangesAsync();
    }
}

app.Run();

public static class DotEnv
{
    public static void Load()
    {
        var candidates = new List<string?>
        {
            Directory.GetCurrentDirectory(),
            AppDomain.CurrentDomain.BaseDirectory
        };

        foreach (var startDir in candidates)
        {
            if (string.IsNullOrEmpty(startDir)) continue;

            var dir = new DirectoryInfo(startDir);
            while (dir != null)
            {
                var envPath = Path.Combine(dir.FullName, ".env");
                if (File.Exists(envPath))
                {
                    Console.WriteLine($"[Config] Archivo .env cargado exitosamente desde: {envPath}");
                    LoadFile(envPath);
                    return;
                }
                dir = dir.Parent;
            }
        }
    }

    private static void LoadFile(string filePath)
    {
        var isDevelopmentHost = string.Equals(
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
            "Development",
            StringComparison.OrdinalIgnoreCase);

        foreach (var rawLine in File.ReadAllLines(filePath))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                continue;

            var equalsIndex = line.IndexOf('=');
            if (equalsIndex <= 0)
                continue;

            var key = line[..equalsIndex].Trim();
            var value = line[(equalsIndex + 1)..].Trim();

            if (isDevelopmentHost &&
                (string.Equals(key, "ASPNETCORE_HTTP_PORTS", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(key, "ASPNETCORE_HTTPS_PORTS", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (value.Length >= 2 && ((value.StartsWith('"') && value.EndsWith('"')) || (value.StartsWith('\'') && value.EndsWith('\''))))
            {
                value = value[1..^1];
            }

            // No sobrescribir variables ya definidas por launchSettings.json o Docker
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            // Mapear compatibilidad entre ':' y '__' para configuración .NET
            if (key.Contains("__"))
            {
                var altKey = key.Replace("__", ":");
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(altKey)))
                    Environment.SetEnvironmentVariable(altKey, value);
            }
            else if (key.Contains(':'))
            {
                var altKey = key.Replace(":", "__");
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(altKey)))
                    Environment.SetEnvironmentVariable(altKey, value);
            }
        }
    }
}
