using System.Net;
using System.Web;
using DonBot.Api.Endpoints;
using DonBot.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DonBot.Tests.Services.ApiEndpoints;

public class AuthEndpointsIntegrationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("wrong-state")]
    public async Task DiscordCallback_RequiresMatchingBrowserState(string? state)
    {
        using var host = new MinimalApiHost(app => app.MapAuthEndpoints());
        var login = await host.Client.GetAsync("/auth/discord");
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-donbot_oauth_state=", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);

        var validState = HttpUtility.ParseQueryString(login.Headers.Location!.Query)["state"];
        using var callback = new HttpRequestMessage(HttpMethod.Get,
            $"/auth/discord/callback?code=test-code&state={HttpUtility.UrlEncode(state ?? validState)}");
        if (state is not null)
        {
            callback.Headers.Add("Cookie", cookie.Split(';')[0]);
        }
        var response = await host.Client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("?reason=invalid_state", response.Headers.Location!.Query);
    }

    [Fact]
    public async Task DiscordCallback_MatchingBrowserState_RestoresReturnPathAndClearsState()
    {
        using var handler = new DiscordOAuthHandler();
        using var host = new MinimalApiHost(app => app.MapAuthEndpoints(), services =>
        {
            var configuration = new ConfigurationManager();
            configuration["DonBotJwtKey"] = "test-jwt-signing-key-must-be-at-least-256-bits";
            services.AddSingleton<IConfiguration>(configuration);
        }, handler);
        var login = await host.Client.GetAsync("/auth/discord?returnTo=%2Flogs%2Fupload%3Ftab%3Dfiles");
        var state = HttpUtility.ParseQueryString(login.Headers.Location!.Query)["state"];
        using var callback = new HttpRequestMessage(HttpMethod.Get,
            $"/auth/discord/callback?code=test-code&state={HttpUtility.UrlEncode(state)}");
        callback.Headers.Add("Cookie", Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0]);

        var response = await host.Client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/logs/upload?tab=files", response.Headers.Location!.PathAndQuery);
        var cookies = response.Headers.GetValues("Set-Cookie");
        Assert.Contains(cookies, cookie => cookie.StartsWith("__Host-donbot_oauth_state=;"));
        Assert.Contains(cookies, cookie => cookie.StartsWith("donbot_token="));
    }

    [Fact]
    public async Task Logout_ExpiresSessionCookieForTheConfiguredDomain()
    {
        using var host = new MinimalApiHost(app => app.MapAuthEndpoints(), services =>
        {
            var configuration = new ConfigurationManager();
            configuration["CookieDomain"] = ".example.test";
            services.AddSingleton<IConfiguration>(configuration);
        });

        var response = await host.Client.PostAsync("/auth/logout", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie =>
            cookie.StartsWith("donbot_token=;") && cookie.Contains("domain=.example.test") && cookie.Contains("expires="));
    }

    private sealed class DiscordOAuthHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var json = request.RequestUri!.AbsolutePath == "/api/oauth2/token"
                ? """{"access_token":"test-token"}"""
                : """{"id":"123","username":"test-user"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
