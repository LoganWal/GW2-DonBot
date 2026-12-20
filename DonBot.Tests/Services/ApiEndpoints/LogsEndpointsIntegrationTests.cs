using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DonBot.Api.Endpoints;
using DonBot.Api.Services;
using DonBot.Core.Models.Entities;
using DonBot.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DonBot.Tests.Services.ApiEndpoints;

public class LogsEndpointsIntegrationTests
{
    private static MinimalApiHost NewHost(HttpMessageHandler? wingmanHandler = null) =>
        new(app => app.MapLogsEndpoints(), services =>
            services.AddSingleton<IUserGuildsService>(new TestUserGuilds(42)), wingmanHandler);

    [Fact]
    public async Task GetLogs_NoAuth_Returns401()
    {
        using var host = NewHost();
        var response = await host.Client.GetAsync("/api/logs/");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetLogs_NoLinkedAccount_ReturnsEmptyPage()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/");
        var doc = JsonDocument.Parse(body);

        Assert.Equal(0, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("data").GetArrayLength());
    }

    [Fact]
    public async Task GetLogs_OnlyReturnsLogsThePlayerParticipatedIn()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 0, true, DateTime.UtcNow.AddHours(-1)),
            (2, 1, true, DateTime.UtcNow.AddHours(-2)));
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            // a fight the user did NOT participate in
            db.FightLog.Add(new FightLog { FightLogId = 99, FightType = 0, FightStart = DateTime.UtcNow, Url = "u99" });
            db.PlayerFightLog.Add(new PlayerFightLog
            {
                PlayerFightLogId = 99,
                FightLogId = 99,
                GuildWarsAccountName = "Other.5678",
                CharacterName = "Other"
            });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/");
        var doc = JsonDocument.Parse(body);

        Assert.Equal(2, doc.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task GetLogs_OrderedByFightStartDescending()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 0, true, DateTime.UtcNow.AddHours(-2)),
            (2, 0, true, DateTime.UtcNow.AddHours(-1)));
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal(2, data[0].GetProperty("fightLogId").GetInt64());
        Assert.Equal(1, data[1].GetProperty("fightLogId").GetInt64());
    }

    [Fact]
    public async Task GetLogs_FightTypeFilter_OnlyMatchingTypesReturned()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 0, true, DateTime.UtcNow),
            (2, 1, true, DateTime.UtcNow),
            (3, 5, true, DateTime.UtcNow));
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?fightTypes=0,5");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal(2, data.GetArrayLength());
    }

    [Fact]
    public async Task GetLogs_IsSuccessFalseFilter_OnlyFailuresReturned()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 1, true, DateTime.UtcNow),
            (2, 1, false, DateTime.UtcNow));
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?isSuccess=false");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal(1, data.GetArrayLength());
        Assert.Equal(2, data[0].GetProperty("fightLogId").GetInt64());
    }

    [Fact]
    public async Task GetLogs_PagingRespectsPageSizeAndPage()
    {
        using var host = NewHost();
        var fights = Enumerable.Range(1, 5)
            .Select(i => ((long)i, (short)0, true, DateTime.UtcNow.AddMinutes(-i)))
            .ToArray();
        await SeedAccountAndFights(host, "Mine.1234", fights);
        host.AuthenticateAs(123L);

        var page1 = await host.Client.GetStringAsync("/api/logs/?page=1&pageSize=2");
        var page2 = await host.Client.GetStringAsync("/api/logs/?page=2&pageSize=2");

        Assert.Equal(2, JsonDocument.Parse(page1).RootElement.GetProperty("data").GetArrayLength());
        Assert.Equal(2, JsonDocument.Parse(page2).RootElement.GetProperty("data").GetArrayLength());
        Assert.Equal(5, JsonDocument.Parse(page1).RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task GetLogs_InvalidPaging_ReturnsNormalizedMetadata()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234", (1, 0, true, DateTime.UtcNow));
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?page=-2&pageSize=0");
        var doc = JsonDocument.Parse(body).RootElement;

        Assert.Equal(1, doc.GetProperty("page").GetInt32());
        Assert.Equal(1, doc.GetProperty("pageSize").GetInt32());
        Assert.Single(doc.GetProperty("data").EnumerateArray());
    }

    [Fact]
    public async Task GetLogs_VeryLargePage_ReturnsEmptyPageWithoutOverflowing()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234", (1, 0, true, DateTime.UtcNow));
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?page=2147483647&pageSize=500");
        var doc = JsonDocument.Parse(body).RootElement;

        Assert.Equal(1, doc.GetProperty("total").GetInt32());
        Assert.Empty(doc.GetProperty("data").EnumerateArray());
    }

    [Fact]
    public async Task GetLogs_DurationRangeAndSort_AreAppliedBeforePaging()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 1, true, DateTime.UtcNow),
            (2, 1, true, DateTime.UtcNow),
            (3, 1, true, DateTime.UtcNow));
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var fights = await db.FightLog.OrderBy(fight => fight.FightLogId).ToListAsync();
            fights[0].FightDurationInMs = 10_000;
            fights[1].FightDurationInMs = 20_000;
            fights[2].FightDurationInMs = 30_000;
            db.FightLog.UpdateRange(fights);
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?minDurationSeconds=15&maxDurationSeconds=30&sortField=fightDurationInMs&sortOrder=asc&pageSize=1");
        var doc = JsonDocument.Parse(body).RootElement;

        Assert.Equal(2, doc.GetProperty("total").GetInt32());
        Assert.Equal(2, doc.GetProperty("data")[0].GetProperty("fightLogId").GetInt64());
    }

    [Fact]
    public async Task GetLogs_PlaystyleFilter_ReturnsMatchingRoleAndLabel()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.GuildWarsAccount.Add(new GuildWarsAccount
            {
                GuildWarsAccountId = Guid.NewGuid(),
                DiscordId = 123L,
                GuildWarsAccountName = "Mine.1234"
            });
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 1, FightStart = DateTime.UtcNow.AddMinutes(-2), Url = "u1" },
                new FightLog { FightLogId = 2, FightType = 1, FightStart = DateTime.UtcNow.AddMinutes(-1), Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog
                {
                    PlayerFightLogId = 1,
                    FightLogId = 1,
                    GuildWarsAccountName = "Mine.1234",
                    CharacterName = "DpsChar",
                    Playstyle = "dps"
                },
                new PlayerFightLog
                {
                    PlayerFightLogId = 2,
                    FightLogId = 2,
                    GuildWarsAccountName = "Mine.1234",
                    CharacterName = "BoonChar",
                    Playstyle = "boon-dps"
                });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?playstyles=boon-dps");
        var doc = JsonDocument.Parse(body).RootElement;
        var data = doc.GetProperty("data");

        Assert.Equal(1, doc.GetProperty("total").GetInt32());
        Assert.Equal(2, data[0].GetProperty("fightLogId").GetInt64());
        Assert.Equal("boon-dps", data[0].GetProperty("playstyle").GetString());
        Assert.Equal("Boon DPS", data[0].GetProperty("playstyleLabel").GetString());
    }

    [Fact]
    public async Task GetLogs_PlaystyleSort_UsesDisplayedLabel()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.GuildWarsAccount.Add(new GuildWarsAccount { GuildWarsAccountId = Guid.NewGuid(), DiscordId = 123L, GuildWarsAccountName = "Mine.1234" });
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 1, FightStart = DateTime.UtcNow, Url = "u1" },
                new FightLog { FightLogId = 2, FightType = 1, FightStart = DateTime.UtcNow, Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "Mine.1234", CharacterName = "Dps", Playstyle = "dps" },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "Mine.1234", CharacterName = "Boon", Playstyle = "boon-dps" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?sortField=playstyleLabel&sortOrder=asc");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal("Boon DPS", data[0].GetProperty("playstyleLabel").GetString());
        Assert.Equal("DPS", data[1].GetProperty("playstyleLabel").GetString());
    }

    [Fact]
    public async Task GetLogs_InvalidPlaystyle_DoesNotChangeCharacterSort()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 1, true, DateTime.UtcNow),
            (2, 1, true, DateTime.UtcNow));
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            await db.PlayerFightLog.Where(player => player.FightLogId == 1)
                .ExecuteUpdateAsync(update => update.SetProperty(player => player.CharacterName, "Zulu"));
            await db.PlayerFightLog.Where(player => player.FightLogId == 2)
                .ExecuteUpdateAsync(update => update.SetProperty(player => player.CharacterName, "Alpha"));
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?playstyles=bogus&sortField=characterName&sortOrder=asc");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal("Alpha", data[0].GetProperty("characterName").GetString());
        Assert.Equal("Zulu", data[1].GetProperty("characterName").GetString());
    }

    [Fact]
    public async Task GetLogs_FightSort_UsesDisplayedNameInsteadOfNumericValue()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 0, true, DateTime.UtcNow),
            (2, 27, true, DateTime.UtcNow),
            (3, 40, true, DateTime.UtcNow));
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?sortField=fightType&sortOrder=asc");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal(27, data[0].GetProperty("fightType").GetInt32());
        Assert.Equal(40, data[1].GetProperty("fightType").GetInt32());
        Assert.Equal(0, data[2].GetProperty("fightType").GetInt32());
    }

    [Fact]
    public async Task GetLogs_ComputedWvwPlaystyle_UsesHistoryForPageAndFiltering()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.GuildWarsAccount.Add(new GuildWarsAccount { GuildWarsAccountId = Guid.NewGuid(), DiscordId = 123L, GuildWarsAccountName = "Mine.1234" });
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 0, FightDurationInMs = 60_000, FightStart = DateTime.UtcNow, Url = "heal" },
                new FightLog { FightLogId = 2, FightType = 0, FightDurationInMs = 60_000, FightStart = DateTime.UtcNow.AddMinutes(-1), Url = "dps" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "Mine.1234", CharacterName = "Healer", Healing = 60_000 },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "Mine.1234", CharacterName = "Damage", Damage = 60_000 });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var pageBody = await host.Client.GetStringAsync("/api/logs/?pageSize=1");
        var pageRow = JsonDocument.Parse(pageBody).RootElement.GetProperty("data")[0];
        var filteredBody = await host.Client.GetStringAsync("/api/logs/?playstyles=heal-support&sortField=characterName&sortOrder=asc");
        var filtered = JsonDocument.Parse(filteredBody).RootElement;

        Assert.Equal("heal-support", pageRow.GetProperty("playstyle").GetString());
        Assert.Equal("Heal Support", pageRow.GetProperty("playstyleLabel").GetString());
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());
        Assert.Equal("Healer", filtered.GetProperty("data")[0].GetProperty("characterName").GetString());
    }

    [Fact]
    public async Task GetLogs_CharacterSort_UsesFilteredDisplayedCharacter()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.GuildWarsAccount.Add(new GuildWarsAccount { GuildWarsAccountId = Guid.NewGuid(), DiscordId = 123L, GuildWarsAccountName = "Mine.1234" });
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 1, FightStart = DateTime.UtcNow, Url = "u1" },
                new FightLog { FightLogId = 2, FightType = 1, FightStart = DateTime.UtcNow, Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "Mine.1234", CharacterName = "Aardvark", Playstyle = "boon-dps" },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 1, GuildWarsAccountName = "Mine.1234", CharacterName = "Zulu", Playstyle = "dps" },
                new PlayerFightLog { PlayerFightLogId = 3, FightLogId = 2, GuildWarsAccountName = "Mine.1234", CharacterName = "Beta", Playstyle = "dps" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?playstyles=dps&sortField=characterName&sortOrder=asc");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal("Beta", data[0].GetProperty("characterName").GetString());
        Assert.Equal("Zulu", data[1].GetProperty("characterName").GetString());
    }

    [Fact]
    public async Task GetMyCharacters_NoAuth_Returns401()
    {
        using var host = NewHost();
        var response = await host.Client.GetAsync("/api/logs/characters");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetMyCharacters_NoFights_ReturnsEmpty()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var body = await host.Client.GetStringAsync("/api/logs/characters");
        Assert.Equal("[]", body);
    }

    [Fact]
    public async Task GetMyCharacters_DistinctOrderedByName()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.GuildWarsAccount.Add(new GuildWarsAccount
            {
                GuildWarsAccountId = Guid.NewGuid(),
                DiscordId = 123L,
                GuildWarsAccountName = "Mine.1234"
            });
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightStart = DateTime.UtcNow, Url = "u1" },
                new FightLog { FightLogId = 2, FightStart = DateTime.UtcNow, Url = "u2" },
                new FightLog { FightLogId = 3, FightStart = DateTime.UtcNow, Url = "u3" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "Mine.1234", CharacterName = "Charlie" },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "Mine.1234", CharacterName = "Alpha" },
                new PlayerFightLog { PlayerFightLogId = 3, FightLogId = 3, GuildWarsAccountName = "Mine.1234", CharacterName = "Alpha" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/characters");
        var doc = JsonDocument.Parse(body);

        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal("Alpha", doc.RootElement[0].GetString());
        Assert.Equal("Charlie", doc.RootElement[1].GetString());
    }

    [Fact]
    public async Task GetMyGuilds_GlobalFirst_AndGuildFilterLimitsLogs()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234",
            (1, 1, true, DateTime.UtcNow),
            (2, 1, true, DateTime.UtcNow));
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var fights = await db.FightLog.OrderBy(fight => fight.FightLogId).ToListAsync();
            fights[0].GuildId = -1;
            fights[1].GuildId = 42;
            db.FightLog.UpdateRange(fights);
            db.Guild.Add(new Guild { GuildId = 42, GuildName = "Test Guild" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var guildBody = await host.Client.GetStringAsync("/api/logs/guilds");
        var guilds = JsonDocument.Parse(guildBody).RootElement;
        var logsBody = await host.Client.GetStringAsync("/api/logs/?guildIds=-1");
        var logs = JsonDocument.Parse(logsBody).RootElement.GetProperty("data");

        Assert.Equal("-1", guilds[0].GetProperty("guildId").GetString());
        Assert.Equal("Global", guilds[0].GetProperty("guildName").GetString());
        Assert.Single(logs.EnumerateArray());
        Assert.Equal("Global", logs[0].GetProperty("guildName").GetString());
    }

    [Fact]
    public async Task GetLogs_GuildSort_UsesDisplayedGlobalName()
    {
        using var host = NewHost();
        await SeedAccountAndFights(host, "Mine.1234", (1, 1, true, DateTime.UtcNow), (2, 1, true, DateTime.UtcNow));
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var fights = await db.FightLog.OrderBy(fight => fight.FightLogId).ToListAsync();
            fights[0].GuildId = -1;
            fights[1].GuildId = 42;
            db.FightLog.UpdateRange(fights);
            db.Guild.Add(new Guild { GuildId = 42, GuildName = "Alpha Guild" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/?sortField=guildName&sortOrder=asc");
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");

        Assert.Equal("Alpha Guild", data[0].GetProperty("guildName").GetString());
        Assert.Equal("Global", data[1].GetProperty("guildName").GetString());
    }

    [Fact]
    public async Task GetLog_NotFound_Returns404()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var response = await host.Client.GetAsync("/api/logs/9999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetLog_ReturnsLogPlayersAndMechanics()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.Add(new FightLog { FightLogId = 5, FightType = 1, FightStart = DateTime.UtcNow, Url = "u5" });
            db.PlayerFightLog.Add(new PlayerFightLog
            {
                PlayerFightLogId = 1,
                FightLogId = 5,
                GuildWarsAccountName = "P.1234",
                CharacterName = "C"
            });
            db.PlayerFightLogMechanic.Add(new PlayerFightLogMechanic
            {
                PlayerFightLogId = 1,
                MechanicName = "Oils",
                MechanicCount = 3
            });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var body = await host.Client.GetStringAsync("/api/logs/5");
        var doc = JsonDocument.Parse(body);

        Assert.Equal(5, doc.RootElement.GetProperty("log").GetProperty("fightLogId").GetInt64());
        Assert.Equal(1, doc.RootElement.GetProperty("players").GetArrayLength());
        Assert.Equal(1, doc.RootElement.GetProperty("mechanics").GetArrayLength());
    }

    [Fact]
    public async Task GuildLogAccess_UsesMembershipForBrowsingDetailsAndAggregation()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.GuildWarsAccount.Add(new GuildWarsAccount
            {
                GuildWarsAccountId = Guid.NewGuid(), DiscordId = 123, GuildWarsAccountName = "ExMember.1234"
            });
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, GuildId = 42, FightStart = DateTime.UtcNow, Url = "u1" },
                new FightLog { FightLogId = 2, GuildId = 43, FightStart = DateTime.UtcNow, Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { FightLogId = 1, GuildWarsAccountName = "Member.1234", CharacterName = "Member" },
                new PlayerFightLog { FightLogId = 2, GuildWarsAccountName = "ExMember.1234", CharacterName = "ExMember" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var guilds = JsonDocument.Parse(await host.Client.GetStringAsync("/api/logs/guilds")).RootElement;
        Assert.Equal("42", Assert.Single(guilds.EnumerateArray()).GetProperty("guildId").GetString());
        var history = JsonDocument.Parse(await host.Client.GetStringAsync("/api/logs/")).RootElement;
        Assert.Equal(0, history.GetProperty("total").GetInt32());
        var logs = JsonDocument.Parse(await host.Client.GetStringAsync("/api/logs/?guildIds=42,43")).RootElement;
        Assert.Equal(1, Assert.Single(logs.GetProperty("data").EnumerateArray()).GetProperty("fightLogId").GetInt64());
        using var details = await host.Client.GetAsync("/api/logs/1");
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        Assert.True(details.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/api/logs/2")).StatusCode);

        var aggregate = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = new[] { 1L, 2L } });
        aggregate.EnsureSuccessStatusCode();
        var data = await aggregate.Content.ReadAsStringAsync();
        Assert.Equal(1, JsonDocument.Parse(data).RootElement.GetProperty("totalLogs").GetInt32());
        Assert.Contains("Member.1234", data);
        Assert.DoesNotContain("ExMember.1234", data);

        using var enemyReport = await host.Client.PostAsJsonAsync("/api/logs/know-my-enemy", new { LogIds = new[] { 1L, 2L } });
        enemyReport.EnsureSuccessStatusCode();
        var enemyData = JsonDocument.Parse(await enemyReport.Content.ReadAsStringAsync());
        Assert.Equal(1, enemyData.RootElement.GetProperty("logsProcessed").GetInt32());
    }

    [Fact]
    public async Task SubmitToWingman_SkipsLogsFromGuildsTheCallerHasNotJoined()
    {
        var calls = 0;
        using var handler = new ApiStubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var host = NewHost(handler);
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.Add(new FightLog
            {
                FightLogId = 1, GuildId = 43, FightType = 1, FightStart = DateTime.UtcNow, Url = "https://dps.report/abc"
            });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/wingman", new { LogIds = new[] { 1L } });

        response.EnsureSuccessStatusCode();
        Assert.Equal(0, calls);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, body.RootElement.GetProperty("submitted").GetInt32());
    }

    [Fact]
    public async Task AggregateLogs_EmptyIds_Returns400()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var response = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = Array.Empty<long>() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/logs/aggregate")]
    [InlineData("/api/logs/know-my-enemy")]
    [InlineData("/api/logs/wingman")]
    public async Task LogIdActions_NullIds_Return400(string endpoint)
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var response = await host.Client.PostAsJsonAsync(endpoint, new { LogIds = (long[]?)null });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AggregateLogs_UnknownIds_Returns404()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var response = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = new[] { 999L } });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AggregateLogs_MajorityWvw_TypeIsWvw()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var t = DateTime.UtcNow;
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 0, FightDurationInMs = 60_000, FightStart = t, Url = "u1" },
                new FightLog { FightLogId = 2, FightType = 0, FightDurationInMs = 60_000, FightStart = t, Url = "u2" },
                new FightLog { FightLogId = 3, FightType = 1, FightDurationInMs = 60_000, FightStart = t, Url = "u3" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "A", CharacterName = "C", Damage = 100 },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "A", CharacterName = "C", Damage = 200 },
                new PlayerFightLog { PlayerFightLogId = 3, FightLogId = 3, GuildWarsAccountName = "A", CharacterName = "C", Damage = 300 });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = new[] { 1L, 2L, 3L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        Assert.Equal("wvw", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("totalLogs").GetInt32());
    }

    [Fact]
    public async Task AggregateLogs_MajorityPve_TypeIsPve()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var t = DateTime.UtcNow;
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 1, FightDurationInMs = 60_000, FightStart = t, Url = "u1" },
                new FightLog { FightLogId = 2, FightType = 5, FightDurationInMs = 60_000, FightStart = t, Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog { PlayerFightLogId = 1, FightLogId = 1, GuildWarsAccountName = "A", CharacterName = "C", Damage = 100 },
                new PlayerFightLog { PlayerFightLogId = 2, FightLogId = 2, GuildWarsAccountName = "A", CharacterName = "C", Damage = 200 });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = new[] { 1L, 2L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        Assert.Equal("pve", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task AggregateLogs_MixedPlaystyles_ReturnsMixedSummaryAndBreakdown()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            var t = DateTime.UtcNow;
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 1, FightDurationInMs = 60_000, FightStart = t, Url = "u1" },
                new FightLog { FightLogId = 2, FightType = 1, FightDurationInMs = 60_000, FightStart = t.AddMinutes(2), Url = "u2" });
            db.PlayerFightLog.AddRange(
                new PlayerFightLog
                {
                    PlayerFightLogId = 1,
                    FightLogId = 1,
                    GuildWarsAccountName = "A",
                    CharacterName = "C",
                    Playstyle = "dps",
                    Damage = 100
                },
                new PlayerFightLog
                {
                    PlayerFightLogId = 2,
                    FightLogId = 2,
                    GuildWarsAccountName = "A",
                    CharacterName = "C",
                    Playstyle = "boon-dps",
                    Damage = 200
                });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = new[] { 1L, 2L } });
        var body = await response.Content.ReadAsStringAsync();
        var player = JsonDocument.Parse(body).RootElement.GetProperty("players")[0];
        var breakdown = player.GetProperty("playstyleBreakdown");

        Assert.Equal("Mixed", player.GetProperty("playstyle").GetString());
        Assert.Equal(2, breakdown.GetArrayLength());
        Assert.Contains(breakdown.EnumerateArray(), row =>
            row.GetProperty("key").GetString() == "dps" &&
            row.GetProperty("count").GetInt32() == 1);
        Assert.Contains(breakdown.EnumerateArray(), row =>
            row.GetProperty("key").GetString() == "boon-dps" &&
            row.GetProperty("count").GetInt32() == 1);
    }

    [Fact]
    public async Task AggregateLogs_ReturnsBoonGenerationAndRole()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.Add(new FightLog
            {
                FightLogId = 1,
                FightType = 1,
                FightDurationInMs = 60_000,
                FightStart = DateTime.UtcNow,
                Url = "u1"
            });
            db.PlayerFightLog.Add(new PlayerFightLog
            {
                PlayerFightLogId = 1,
                FightLogId = 1,
                GuildWarsAccountName = "A",
                CharacterName = "C",
                Damage = 100,
                QuicknessDuration = 12.25m,
                AlacDuration = 9.5m,
                QuicknessGenGroup = 72.5m,
                AlacGenGroup = 81.25m,
                BoonRole = "boon-dps"
            });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/aggregate", new { LogIds = new[] { 1L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        var player = doc.RootElement.GetProperty("players")[0];
        Assert.Equal(12.25m, player.GetProperty("quicknessDuration").GetDecimal());
        Assert.Equal(9.5m, player.GetProperty("alacDuration").GetDecimal());
        Assert.Equal(72.5m, player.GetProperty("quicknessGenGroup").GetDecimal());
        Assert.Equal(81.25m, player.GetProperty("alacGenGroup").GetDecimal());
        Assert.Equal("boon-dps", player.GetProperty("boonRole").GetString());
        Assert.Equal("Boon DPS", player.GetProperty("playstyle").GetString());

        var timelinePlayer = doc.RootElement.GetProperty("timeline")[0].GetProperty("players")[0];
        Assert.Equal(72.5m, timelinePlayer.GetProperty("quicknessGenGroup").GetDecimal());
        Assert.Equal(81.25m, timelinePlayer.GetProperty("alacGenGroup").GetDecimal());
        Assert.Equal("boon-dps", timelinePlayer.GetProperty("boonRole").GetString());
        Assert.Equal("boon-dps", timelinePlayer.GetProperty("playstyle").GetString());
    }

    [Fact]
    public async Task SubmitToWingman_EmptyIds_Returns400()
    {
        using var host = NewHost();
        host.AuthenticateAs(123L);
        var response = await host.Client.PostAsJsonAsync("/api/logs/wingman", new { LogIds = Array.Empty<long>() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitToWingman_NoEligibleLogs_ReturnsZeroSubmitted()
    {
        // Only WvW logs and a PvE log without a dps.report URL
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 0, FightStart = DateTime.UtcNow, Url = "https://wvw.report/abc" },
                new FightLog { FightLogId = 2, FightType = 1, FightStart = DateTime.UtcNow, Url = "https://example.com/abc" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/wingman", new { LogIds = new[] { 1L, 2L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        Assert.Equal(0, doc.RootElement.GetProperty("submitted").GetInt32());
    }

    [Fact]
    public async Task SubmitToWingman_HttpDpsReportUrl_IsNotEligible()
    {
        using var host = NewHost();
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.Add(new FightLog
            {
                FightLogId = 1,
                FightType = 1,
                FightStart = DateTime.UtcNow,
                Url = "http://dps.report/abc"
            });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/wingman", new { LogIds = new[] { 1L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        Assert.Equal(0, doc.RootElement.GetProperty("submitted").GetInt32());
    }

    [Fact]
    public async Task SubmitToWingman_EligiblePveLogs_SubmittedToStubbedHttp()
    {
        var calls = 0;
        var requestedUrls = new List<string>();
        var handler = new ApiStubHandler(req =>
        {
            calls++;
            var requestedUrl = req.RequestUri!.ToString();
            requestedUrls.Add(requestedUrl);
            Assert.Contains("gw2wingman.nevermindcreations.de/api/importLogQueued", requestedUrl);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var host = NewHost(handler);
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.AddRange(
                new FightLog { FightLogId = 1, FightType = 1, FightStart = DateTime.UtcNow, Url = "https://b.dps.report/abc" },
                new FightLog { FightLogId = 2, FightType = 5, FightStart = DateTime.UtcNow, Url = "https://dps.report/xyz" },
                new FightLog { FightLogId = 3, FightType = 6, FightStart = DateTime.UtcNow, Url = "https://dps.report/getJson?permalink=json" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/wingman", new { LogIds = new[] { 1L, 2L, 3L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        Assert.Equal(3, doc.RootElement.GetProperty("submitted").GetInt32());
        Assert.Equal(3, calls);
        Assert.Contains(requestedUrls, url => url.Contains(Uri.EscapeDataString("https://dps.report/abc")));
        Assert.Contains(requestedUrls, url => url.Contains(Uri.EscapeDataString("https://dps.report/xyz")));
        Assert.Contains(requestedUrls, url => url.Contains(Uri.EscapeDataString("https://dps.report/json")));
    }

    [Fact]
    public async Task SubmitToWingman_HttpFailure_RecordedAsUnsuccessful()
    {
        var handler = new ApiStubHandler(_ => throw new HttpRequestException("boom"));
        using var host = NewHost(handler);
        await using (var db = await host.DbFactory.CreateDbContextAsync())
        {
            db.FightLog.Add(new FightLog { FightLogId = 1, FightType = 1, FightStart = DateTime.UtcNow, Url = "https://b.dps.report/abc" });
            await db.SaveChangesAsync();
        }
        host.AuthenticateAs(123L);

        var response = await host.Client.PostAsJsonAsync("/api/logs/wingman", new { LogIds = new[] { 1L } });
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);

        Assert.Equal(1, doc.RootElement.GetProperty("submitted").GetInt32());
        Assert.False(doc.RootElement.GetProperty("results")[0].GetProperty("success").GetBoolean());
    }

    private static async Task SeedAccountAndFights(
        MinimalApiHost host,
        string accountName,
        params (long FightLogId, short FightType, bool IsSuccess, DateTime FightStart)[] fights)
    {
        await using var db = await host.DbFactory.CreateDbContextAsync();
        db.GuildWarsAccount.Add(new GuildWarsAccount
        {
            GuildWarsAccountId = Guid.NewGuid(),
            DiscordId = 123L,
            GuildWarsAccountName = accountName
        });
        foreach (var f in fights)
        {
            db.FightLog.Add(new FightLog
            {
                FightLogId = f.FightLogId,
                FightType = f.FightType,
                FightStart = f.FightStart,
                IsSuccess = f.IsSuccess,
                Url = $"u{f.FightLogId}"
            });
            db.PlayerFightLog.Add(new PlayerFightLog
            {
                PlayerFightLogId = f.FightLogId,
                FightLogId = f.FightLogId,
                GuildWarsAccountName = accountName,
                CharacterName = "Char"
            });
        }
        await db.SaveChangesAsync();
    }

    private sealed class ApiStubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
