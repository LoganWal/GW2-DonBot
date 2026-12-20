using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using DonBot.Services.SecretsServices;
using Microsoft.IdentityModel.Tokens;

namespace DonBot.Api.Endpoints;

public static class AuthEndpoints
{
    private const int StateNonceLength = 64;

    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapGet("/auth/discord", HandleDiscordLogin);
        app.MapGet("/auth/discord/callback", HandleDiscordCallback);
        app.MapPost("/auth/logout", HandleLogout);
        app.MapGet("/auth/me", HandleMe).RequireAuthorization();
    }

    private static IResult HandleDiscordLogin(
        string? returnTo,
        ISecretService secretService,
        IConfiguration configuration,
        HttpContext httpContext,
        IHostEnvironment env)
    {
        var clientId = secretService.FetchDiscordClientId();
        var redirectUri = configuration["Discord:RedirectUri"] ?? "http://localhost:5001/auth/discord/callback";
        var encodedRedirectUri = HttpUtility.UrlEncode(redirectUri);
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(StateNonceLength / 2))
            + (IsSafeReturnPath(returnTo) ? returnTo : "/dashboard");
        var cookie = StateCookieOptions(env);
        cookie.MaxAge = TimeSpan.FromMinutes(10);
        httpContext.Response.Cookies.Append(StateCookieName(env), state, cookie);
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
        var url = $"https://discord.com/api/oauth2/authorize?client_id={clientId}&redirect_uri={encodedRedirectUri}&response_type=code&scope=identify+guilds&state={HttpUtility.UrlEncode(state)}";
        return Results.Redirect(url);
    }

    private static string StateCookieName(IHostEnvironment env) =>
        env.IsDevelopment() ? "donbot_oauth_state" : "__Host-donbot_oauth_state";

    private static CookieOptions StateCookieOptions(IHostEnvironment env) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = !env.IsDevelopment(),
        Path = "/"
    };

    private static bool IsSafeReturnPath(string? path)
    {
        // Only accept relative same-origin paths to prevent open-redirect attacks.
        return path is { Length: > 0 and <= 1024 }
            && path.StartsWith('/')
            && !path.StartsWith("//")
            && !path.Contains('\\')
            && !path.Any(char.IsControl);
    }

    private static async Task<IResult> HandleDiscordCallback(
        string? code,
        string? state,
        HttpContext httpContext,
        ISecretService secretService,
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        IHostEnvironment env)
    {
        var nuxtBaseUrl = configuration["Nuxt:BaseUrl"] ?? "http://localhost:3000";
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";

        var cookieName = StateCookieName(env);
        if (state is null || state.Length <= StateNonceLength ||
            !httpContext.Request.Cookies.TryGetValue(cookieName, out var expectedState) ||
            !string.Equals(state, expectedState, StringComparison.Ordinal) ||
            !IsSafeReturnPath(state[StateNonceLength..]))
        {
            return Results.Redirect($"{nuxtBaseUrl}/auth/error?reason=invalid_state");
        }

        httpContext.Response.Cookies.Delete(cookieName, StateCookieOptions(env));
        var returnPath = state[StateNonceLength..];

        if (string.IsNullOrEmpty(code))
        {
            return Results.Redirect($"{nuxtBaseUrl}/auth/error?reason=no_code");
        }

        var clientId = secretService.FetchDiscordClientId();
        var clientSecret = secretService.FetchDiscordClientSecret();
        var redirectUri = configuration["Discord:RedirectUri"] ?? "http://localhost:5001/auth/discord/callback";
        var jwtKey = configuration["DonBotJwtKey"] ?? Environment.GetEnvironmentVariable("DonBotJwtKey")
            ?? throw new InvalidOperationException("'DonBotJwtKey' is not configured. Set it in appsettings.user.json or the .env file.");

        var client = httpClientFactory.CreateClient();

        var tokenResponse = await client.PostAsync("https://discord.com/api/oauth2/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri
            }));

        if (!tokenResponse.IsSuccessStatusCode)
        {
            return Results.Redirect($"{nuxtBaseUrl}/auth/error?reason=token_exchange_failed");
        }

        var tokenJson = await tokenResponse.Content.ReadAsStringAsync();
        var tokenData = JsonDocument.Parse(tokenJson);
        var accessToken = tokenData.RootElement.GetProperty("access_token").GetString();

        if (string.IsNullOrEmpty(accessToken))
        {
            return Results.Redirect($"{nuxtBaseUrl}/auth/error?reason=no_access_token");
        }

        var userRequest = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/users/@me");
        userRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        var userResponse = await client.SendAsync(userRequest);

        if (!userResponse.IsSuccessStatusCode)
        {
            return Results.Redirect($"{nuxtBaseUrl}/auth/error?reason=user_fetch_failed");
        }

        var userJson = await userResponse.Content.ReadAsStringAsync();
        var userData = JsonDocument.Parse(userJson);
        var discordId = userData.RootElement.GetProperty("id").GetString() ?? "";
        var username = userData.RootElement.GetProperty("username").GetString() ?? "";

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var jwtToken = new JwtSecurityToken(
            claims: [
                new Claim("discord_id", discordId),
                new Claim("username", username),
                new Claim("discord_access_token", accessToken)
            ],
            expires: DateTime.UtcNow.AddDays(7),
            signingCredentials: credentials);
        var tokenString = new JwtSecurityTokenHandler().WriteToken(jwtToken);

        httpContext.Response.Cookies.Append("donbot_token", tokenString, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = !env.IsDevelopment(),
            Domain = configuration["CookieDomain"] is { Length: > 0 } d ? d : null,
            Expires = DateTimeOffset.UtcNow.AddDays(7)
        });

        return Results.Redirect($"{nuxtBaseUrl}{returnPath}");
    }

    private static IResult HandleLogout(HttpContext httpContext, IConfiguration configuration)
    {
        DeleteSessionCookie(httpContext, configuration);
        return Results.Ok();
    }

    private static IResult HandleMe(ClaimsPrincipal user, HttpContext httpContext, IConfiguration configuration)
    {
        // Force old JWTs without the Discord guilds scope through login again.
        if (string.IsNullOrEmpty(user.FindFirst("discord_access_token")?.Value))
        {
            DeleteSessionCookie(httpContext, configuration);
            return Results.Unauthorized();
        }

        var discordId = user.FindFirst("discord_id")?.Value ?? "";
        var username = user.FindFirst("username")?.Value ?? "";
        var bannerIds = configuration["CookieBanner:UserIds"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? [];
        var showCookieBanner = bannerIds.Contains(discordId);
        return Results.Ok(new { discordId, username, showCookieBanner });
    }

    private static void DeleteSessionCookie(HttpContext httpContext, IConfiguration configuration)
    {
        httpContext.Response.Cookies.Delete("donbot_token", new CookieOptions { Path = "/" });
        if (configuration["CookieDomain"] is { Length: > 0 } domain)
        {
            httpContext.Response.Cookies.Delete("donbot_token", new CookieOptions { Domain = domain, Path = "/" });
        }
    }
}
