using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SyncDev.ServiceDefaults;

public sealed class ServiceJwtOptions
{
    public const string SectionName = "Services";
    public string? InternalAuthKey { get; set; }
    public string? CallerIdentity { get; set; }
    public Dictionary<string, string> ServiceKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ServiceTokenService
{
    private const string Issuer = "syncdev-gateway";
    private const string DefaultSubject = "gateway";
    private static readonly byte[] DevFallbackKey = Encoding.UTF8.GetBytes("syncdev-local-dev-only-service-jwt-key-32bytes!");

    private readonly byte[] _signingKey;
    private readonly string _callerSubject;
    private readonly Dictionary<string, byte[]> _audienceKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _timeProvider;

    public ServiceTokenService(
        IConfiguration configuration,
        IHostEnvironment environment,
        TimeProvider? timeProvider = null)
    {
        var configured = configuration["Services:InternalAuthKey"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("Services:InternalAuthKey (at least 32 characters) must be configured outside Development.");
            }

            _signingKey = DevFallbackKey;
        }
        else
        {
            if (configured.Length < 32)
            {
                throw new InvalidOperationException("Services:InternalAuthKey must be at least 32 characters long.");
            }

            _signingKey = SHA256.HashData(Encoding.UTF8.GetBytes(configured));
        }

        _callerSubject = string.IsNullOrWhiteSpace(configuration["Services:CallerIdentity"])
            ? DefaultSubject
            : configuration["Services:CallerIdentity"]!.Trim();

        foreach (var child in configuration.GetSection("Services:ServiceKeys").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value) && child.Value.Length >= 32)
            {
                _audienceKeys[child.Key] = SHA256.HashData(Encoding.UTF8.GetBytes(child.Value));
            }
        }

        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string IssueToken(string audience, TimeSpan? lifetime = null, string? subjectOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        var now = _timeProvider.GetUtcNow();
        var exp = now.Add(lifetime ?? TimeSpan.FromMinutes(2));

        var header = Base64UrlTextEncoder.Encode(Encoding.UTF8.GetBytes("""{"alg":"HS256","typ":"JWT"}"""));
        var payloadJson = JsonSerializer.Serialize(new
        {
            iss = Issuer,
            aud = audience,
            iat = now.ToUnixTimeSeconds(),
            exp = exp.ToUnixTimeSeconds(),
            jti = Guid.NewGuid().ToString("N"),
            sub = string.IsNullOrWhiteSpace(subjectOverride) ? _callerSubject : subjectOverride.Trim(),
        });
        var payload = Base64UrlTextEncoder.Encode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = $"{header}.{payload}";
        var key = _audienceKeys.TryGetValue(audience, out var specific) ? specific : _signingKey;
        var sig = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(signingInput));
        return $"{signingInput}.{Base64UrlTextEncoder.Encode(sig)}";
    }

    public bool TryValidateToken(string? token, string expectedAudience, out string? error)
        => TryValidateToken(token, expectedAudience, out error, out _);

    public bool TryValidateToken(string? token, string expectedAudience, out string? error, out string? subject)
    {
        error = null;
        subject = null;
        if (string.IsNullOrWhiteSpace(token))
        {
            error = "Missing bearer token.";
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            error = "Malformed JWT.";
            return false;
        }

        try
        {
            var signingInputBytes = Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}");
            var actualSig = Base64UrlTextEncoder.Decode(parts[2]);
            var key = _audienceKeys.TryGetValue(expectedAudience, out var specific) ? specific : _signingKey;
            var expectedSig = HMACSHA256.HashData(key, signingInputBytes);
            if (!CryptographicOperations.FixedTimeEquals(actualSig, expectedSig))
            {
                error = "Invalid token signature.";
                return false;
            }

            var payloadBytes = Base64UrlTextEncoder.Decode(parts[1]);
            using var doc = JsonDocument.Parse(payloadBytes);
            var root = doc.RootElement;

            var iss = root.TryGetProperty("iss", out var i) ? i.GetString() : null;
            var aud = root.TryGetProperty("aud", out var a) ? a.GetString() : null;
            var exp = root.TryGetProperty("exp", out var e) ? e.GetInt64() : 0;

            if (!string.Equals(iss, Issuer, StringComparison.Ordinal))
            {
                error = "Unexpected token issuer.";
                return false;
            }

            if (!string.Equals(aud, expectedAudience, StringComparison.Ordinal))
            {
                error = $"Token audience '{aud}' does not match '{expectedAudience}'.";
                return false;
            }

            if (exp <= _timeProvider.GetUtcNow().ToUnixTimeSeconds())
            {
                error = "Service token expired.";
                return false;
            }

            subject = root.TryGetProperty("sub", out var s) ? s.GetString() : null;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            error = "Unreadable token payload.";
            return false;
        }
    }
}

public sealed class ServiceJwtDelegatingHandler : DelegatingHandler
{
    private readonly ServiceTokenService _tokens;
    private readonly string _audience;

    public ServiceJwtDelegatingHandler(ServiceTokenService tokens, string audience)
    {
        _tokens = tokens;
        _audience = audience;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var jwt = _tokens.IssueToken(_audience);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return base.SendAsync(request, cancellationToken);
    }
}

public static class ServiceJwtApplicationExtensions
{
    public static IServiceCollection AddSyncDevServiceTokens(this IServiceCollection services)
    {
        services.AddSingleton<ServiceTokenService>();
        return services;
    }

    public static IApplicationBuilder UseServiceJwtProtection(
        this IApplicationBuilder app,
        string expectedAudience)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAudience);

        return app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
                || context.Request.Path.StartsWithSegments("/alive", StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }

            var tokens = context.RequestServices.GetRequiredService<ServiceTokenService>();
            var authHeader = context.Request.Headers.Authorization.ToString();
            var bearer = authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? authHeader["Bearer ".Length..].Trim()
                : null;

            if (!tokens.TryValidateToken(bearer, expectedAudience, out var error, out var subject))
            {
                var isGrpc = context.Request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true;
                if (isGrpc)
                {
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    context.Response.ContentType = "application/grpc";
                    context.Response.Headers["grpc-status"] = error?.Contains("audience", StringComparison.OrdinalIgnoreCase) == true
                        ? "7" // PermissionDenied
                        : "16"; // Unauthenticated
                    context.Response.Headers["grpc-message"] = Uri.EscapeDataString(error ?? "Unauthorized service call");
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { message = error ?? "Unauthorized service call." });
                return;
            }

            if (!string.IsNullOrWhiteSpace(subject))
            {
                context.Items["SyncDev.ServiceSubject"] = subject;
            }

            await next();
        });
    }
}
