using System.Net;
using System.Text.Json;
using DonBot.Api.Endpoints;
using DonBot.Api.Services;
using DonBot.Core.Models.Entities;
using DonBot.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DonBot.Tests.Services.ApiEndpoints;

public class LeaderboardEndpointsIntegrationTests
{
    private static MinimalApiHost NewHost() => new(app => app.MapLeaderboardEndpoints(), services =>
        services.AddSingleton<IUserGuildsService>(new TestUserGuilds(100)));

    [Fact]
    public async Task GetMyGuilds_NoAuth_Returns401()
    {
        using var host = NewHost();
        var response = await host.Client.GetAsync("/api/guilds/mine");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetMyGuilds_NoDonBotGuilds_ReturnsEmpty()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var body = await host.Client.GetStringAsync("/api/guilds/mine");
        Assert.Equal("[]", body);
    }

    [Fact]
    public async Task GetMyGuilds_ReturnsMembershipsWithoutRequiringALinkedAccountOrPriorFight()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.Guild.AddRange(
                new Guild { GuildId = 100, GuildName = "MyGuild" },
                new Guild { GuildId = 200, GuildName = "OtherGuild" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/guilds/mine");
        var doc = JsonDocument.Parse(body);

        Assert.Equal(1, doc.RootElement.GetArrayLength());
        Assert.Equal("MyGuild", doc.RootElement[0].GetProperty("guildName").GetString());
    }

    [Fact]
    public async Task GetLeaderboard_NoData_ReturnsEmptyWvwAndPveArrays()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/guilds/100/leaderboard");
        var doc = JsonDocument.Parse(body);

        Assert.Equal(0, doc.RootElement.GetProperty("wvw").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("pve").GetArrayLength());
    }

    [Fact]
    public async Task GetLeaderboard_DefaultDays_IncludesOnlyRecentFights()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, GuildId = 100, FightType = 0, FightStart = DateTime.UtcNow.AddDays(-1), FightDurationInMs = 60_000, Url = "u1" },
                new FightLog { FightLogId = 2, GuildId = 100, FightType = 0, FightStart = DateTime.UtcNow.AddDays(-30), FightDurationInMs = 60_000, Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "Recent", CharacterName = "C", Damage = 5000 },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "Old", CharacterName = "C", Damage = 9999 });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/guilds/100/leaderboard");
        var doc = JsonDocument.Parse(body);
        var wvw = doc.RootElement.GetProperty("wvw");

        Assert.Equal(1, wvw.GetArrayLength());
        Assert.Equal("Recent", wvw[0].GetProperty("accountName").GetString());
    }

    [Fact]
    public async Task GetLeaderboard_GuildIdMinus1_ExcludesOtherGuilds()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, GuildId = 100, FightType = 0, FightStart = DateTime.UtcNow.AddDays(-1), FightDurationInMs = 60_000, Url = "u1" },
                new FightLog { FightLogId = 2, GuildId = 200, FightType = 0, FightStart = DateTime.UtcNow.AddDays(-2), FightDurationInMs = 60_000, Url = "u2" },
                new FightLog { FightLogId = 3, GuildId = -1, FightType = 0, FightStart = DateTime.UtcNow.AddDays(-1), FightDurationInMs = 60_000, Url = "u3" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "A", CharacterName = "C", Damage = 1000 },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "B", CharacterName = "C", Damage = 2000 },
                new PlayerFightLog { PlayerFightLogId = 3, FightLogId = 3, GuildWarsAccountName = "C", CharacterName = "C", Damage = 3000 });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/guilds/-1/leaderboard");
        var doc = JsonDocument.Parse(body);

        var accounts = doc.RootElement.GetProperty("wvw").EnumerateArray()
            .Select(row => row.GetProperty("accountName").GetString()).ToArray();
        Assert.Equal(new[] { "A", "C" }, accounts.OrderBy(name => name));
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync("/api/guilds/200/leaderboard")).StatusCode);
    }

    [Fact]
    public async Task GetLeaderboard_ReturnsPlaystyleBuckets()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, GuildId = 100, FightType = 1, FightStart = DateTime.UtcNow.AddDays(-1), FightDurationInMs = 60_000, Url = "pve1" },
                new FightLog { FightLogId = 2, GuildId = 100, FightType = 1, FightStart = DateTime.UtcNow.AddDays(-1), FightDurationInMs = 60_000, Url = "pve2" },
                new FightLog { FightLogId = 3, GuildId = 100, FightType = 0, FightStart = DateTime.UtcNow.AddDays(-1), FightDurationInMs = 60_000, Url = "wvw1" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog
                {
                    PlayerFightLogId = 1,
                    FightLogId = 1,
                    GuildWarsAccountName = "Pure.1234",
                    CharacterName = "C",
                    Playstyle = "dps",
                    Damage = 120_000
                },
                new PlayerFightLog
                {
                    PlayerFightLogId = 2,
                    FightLogId = 2,
                    GuildWarsAccountName = "Boon.1234",
                    CharacterName = "C",
                    Playstyle = "boon-dps",
                    Damage = 60_000,
                    QuicknessDuration = 80
                },
                new PlayerFightLog
                {
                    PlayerFightLogId = 3,
                    FightLogId = 3,
                    GuildWarsAccountName = "Support.1234",
                    CharacterName = "C",
                    Playstyle = "support-dps",
                    Damage = 50_000,
                    Cleanses = 20
                });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/guilds/100/leaderboard");
        var doc = JsonDocument.Parse(body).RootElement;
        var pveGroups = doc.GetProperty("pvePlaystyles");
        var wvwGroups = doc.GetProperty("wvwPlaystyles");

        var boonGroup = Assert.Single(pveGroups.EnumerateArray(), group => group.GetProperty("key").GetString() == "boon-dps");
        Assert.Equal("Boon.1234", boonGroup.GetProperty("players")[0].GetProperty("accountName").GetString());

        var supportGroup = Assert.Single(wvwGroups.EnumerateArray(), group => group.GetProperty("key").GetString() == "support-dps");
        Assert.Equal("Support.1234", supportGroup.GetProperty("players")[0].GetProperty("accountName").GetString());
    }
}
