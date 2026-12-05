using System.Reflection;
using Click2Approve.Application.Abstractions.FileStorage;
using Click2Approve.Application.Abstractions.Identity;
using Click2Approve.Application.Models.Results.Identity;
using Click2Approve.Application.Services.Identity;
using Click2Approve.Domain.Models;
using Click2Approve.Infrastructure.Email;
using Click2Approve.Infrastructure.FileStorage;
using Click2Approve.Infrastructure.Identity;
using Click2Approve.Infrastructure.Persistence;
using Click2Approve.WebApi.Identity;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Click2Approve.WebApi.Extensions;

/// <summary>
/// Extends IServiceCollection interface.
/// </summary>
public static class ServiceCollectionExtensions
{
    private const int MaximumEmailPermitLimit = 1000;
    private const int MaximumEmailWindowMinutes = 1440;

    /// <summary>
    /// Adds email-address rate limiting for anonymous identity email endpoints.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddIdentityRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        foreach (var purpose in Enum.GetValues<AccountEmailPurpose>())
        {
            services.AddOptions<AccountEmailRateLimitOptions>(purpose.ToString())
                .Bind(configuration.GetSection($"Authentication:{purpose}"))
                .Validate(options => options.EmailPermitLimit is >= 1 and <= MaximumEmailPermitLimit
                    && options.EmailWindowMinutes is >= 1 and <= MaximumEmailWindowMinutes, "Invalid account email allowance.")
                .ValidateOnStart();
        }
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IIdentityEmailRateLimitService, IdentityEmailRateLimitService>();
        return services;
    }

    /// <summary>
    /// Adds and configures AuthN/Z services to the service collection.
    /// </summary>
    public static IServiceCollection AddIdentityServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddFido2(options =>
        {
            options.RPID = configuration["Authentication:Passkeys:RelyingPartyId"];
            options.RPName = configuration["Authentication:Passkeys:RelyingPartyName"];
            options.Origins = configuration.GetSection("Authentication:Passkeys:Origins").Get<HashSet<string>>();
        });
        services.TryAddSingleton(TimeProvider.System);
        services.AddAuthentication();
        services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, options =>
        {
            options.BearerTokenExpiration = TimeSpan.FromMinutes(configuration.GetValue<int>("Authentication:Tokens:AccessTokenLifetimeMinutes"));
            options.RefreshTokenExpiration = TimeSpan.FromDays(configuration.GetValue<int>("Authentication:Tokens:RefreshTokenLifetimeDays"));
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(AccountSecurityPolicies.Interactive, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.BearerScheme).RequireAuthenticatedUser());
        services.AddIdentityApiEndpoints<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = configuration.GetValue<int>("Authentication:Password:RequiredLength");
                options.SignIn.RequireConfirmedEmail = configuration.GetValue<bool>("Authentication:VerificationEnabled");
                options.Lockout.MaxFailedAccessAttempts = configuration.GetValue<int>("Authentication:Lockout:MaxFailedAttempts");
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(configuration.GetValue<int>("Authentication:Lockout:DurationMinutes"));
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<ApiDbContext>();
        services.AddScoped<IUserStore<AppUser>, PlaceholderAwareUserStore>();
        services.RemoveAll<IUserValidator<AppUser>>();
        services.AddScoped<IUserValidator<AppUser>, PlaceholderAwareUserValidator>();
        services.AddScoped<IUserIdentityService, UserIdentityService>();
        services.AddScoped<IUserLookupService, UserLookupService>();
        services.AddScoped<IUserProvisioningService, UserProvisioningService>();
        services.AddScoped<ILookupNormalizer, LowerInvariantLookupNormalizer>();
        services.AddSingleton<IEmailSender<AppUser>, IdentityEmailService>();
        return services;
    }

    /// <summary>
    /// Adds and configures Azure Blob Storage services.
    /// </summary>
    public static IServiceCollection AddAzureFileStorageServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IUserFileStorage, AzureUserFileStorage>();
        return services;
    }

    /// <summary>
    /// Adds and configures Swagger services to the service collection.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="additionalDocumentationAssemblies">Assemblies whose XML documentation should also appear in Swagger.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddSwagger(
        this IServiceCollection services,
        params Assembly[] additionalDocumentationAssemblies) =>
        services.AddSwagger("Enter your Identity access token.", additionalDocumentationAssemblies);

    /// <summary>Registers Swagger with the bearer credentials supported by the consuming host.</summary>
    public static IServiceCollection AddSwagger(
        this IServiceCollection services,
        string bearerDescription,
        params Assembly[] additionalDocumentationAssemblies)
    {
        services.AddSwaggerGen(options =>
        {
            options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "Click2Approve.WebApi.xml"));
            foreach (var assembly in additionalDocumentationAssemblies)
            {
                options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, $"{assembly.GetName().Name}.xml"));
            }
            options.OperationFilter<TenantRouteParameterOperationFilter>();
            options.OperationFilter<IdentityAccountOperationFilter>();
            options.AddSecurityDefinition("bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "Opaque token",
                Description = bearerDescription
            });
            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("bearer", document)] = []
            });
        });
        services.AddTransient<IConfigureOptions<SwaggerGenOptions>, ConfigureSwaggerOptions>();
        return services;
    }

    /// <summary>
    /// Applies email-address rate limits to anonymous identity endpoints that send account emails.
    /// </summary>
    /// <param name="builder">The identity API endpoint builder.</param>
    /// <returns>The identity API endpoint builder.</returns>
    public static IEndpointConventionBuilder RequireIdentityRateLimiting(this IEndpointConventionBuilder builder)
    {
        builder.Add(endpointBuilder =>
        {
            if (endpointBuilder is not RouteEndpointBuilder routeEndpointBuilder)
            {
                return;
            }

            if (IsEmailRateLimitedRoute(routeEndpointBuilder.RoutePattern.RawText))
            {
                routeEndpointBuilder.FilterFactories.Add((_, next) => async invocationContext =>
                {
                    var email = GetEmail(invocationContext.Arguments);
                    if (email is null)
                    {
                        return await next(invocationContext);
                    }

                    var services = invocationContext.HttpContext.RequestServices;
                    var normalizer = services.GetRequiredService<ILookupNormalizer>();
                    var rateLimiter = services.GetRequiredService<IIdentityEmailRateLimitService>();
                    var result = await rateLimiter.TryAcquireAsync(
                        normalizer.NormalizeEmail(email),
                        invocationContext.Arguments.Any(argument => argument is ForgotPasswordRequest)
                            ? AccountEmailPurpose.PasswordReset : AccountEmailPurpose.EmailConfirmation,
                        invocationContext.HttpContext.RequestAborted);
                    if (result == IdentityEmailRateLimitResult.RateLimited)
                    {
                        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                    }

                    return await next(invocationContext);
                });
            }
        });
        return builder;
    }

    private static string? GetEmail(IList<object?> arguments)
    {
        return arguments.OfType<ForgotPasswordRequest>().FirstOrDefault()?.Email
            ?? arguments.OfType<ResendConfirmationEmailRequest>().FirstOrDefault()?.Email;
    }

    private static bool IsEmailRateLimitedRoute(string? route)
    {
        return route?.EndsWith("/forgotPassword", StringComparison.Ordinal) == true
            || route?.EndsWith("/resendConfirmationEmail", StringComparison.Ordinal) == true;
    }
}
