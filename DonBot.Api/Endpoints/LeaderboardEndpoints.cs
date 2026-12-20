using System.Security.Claims;
using DonBot.Api.Services;
using DonBot.Core.Models.Entities;
using DonBot.Core.Models.Enums;
using DonBot.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace DonBot.Api.Endpoints;

public static class LeaderboardEndpoints
{
    public static void MapLeaderboardEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/guilds").RequireAuthorization()
            .AddEndpointFilter(FightLogAccess.PreventResponseCachingAsync);
        group.MapGet("/mine", GetMyGuilds);
        group.MapGet("/{guildId:long}/leaderboard", GetLeaderboard);
    }

    private static async Task<IResult> GetMyGuilds(
        ClaimsPrincipal user,
        IUserGuildsService guilds,
        IDbContextFactory<DatabaseContext> dbContextFactory,
        CancellationToken ct)
    {
        await using var context = await dbContextFactory.CreateDbContextAsync(ct);
        return Results.Ok(await FightLogAccess.ListMemberGuildsAsync(context, user, guilds, ct));
    }

    private static async Task<IResult> GetLeaderboard(
        long guildId,
        ClaimsPrincipal user,
        IUserGuildsService guilds,
        IDbContextFactory<DatabaseContext> dbContextFactory,
        CancellationToken ct,
        int days = 7)
    {
        var memberGuildIds = await FightLogAccess.GetMemberGuildIdsAsync(user, guilds, ct);
        if (guildId != -1 && !memberGuildIds.Contains(guildId))
        {
            return Results.Forbid();
        }

        await using var context = await dbContextFactory.CreateDbContextAsync(ct);

        var since = DateTime.UtcNow.AddDays(-days);

        var query = context.PlayerFightLog
            .Join(context.FightLog.WhereGuildIsVisible(memberGuildIds),
                pfl => pfl.FightLogId,
                fl => fl.FightLogId,
                (pfl, fl) => new { pfl, fl })
            .Where(x => x.fl.FightStart >= since);

        if (guildId != -1)
        {
            query = query.Where(x => x.fl.GuildId == guildId);
        }

        var rows = await query
            .Select(x => new LeaderboardSourceRow(
                x.pfl.GuildWarsAccountName,
                x.fl.FightType,
                x.fl.FightDurationInMs,
                x.pfl.Damage,
                x.pfl.Cleave,
                x.pfl.DamageDownContribution,
                x.pfl.Kills,
                x.pfl.Downs,
                x.pfl.Deaths,
                x.pfl.TimesDowned,
                x.pfl.Healing,
                x.pfl.Cleanses,
                x.pfl.Strips,
                x.pfl.NumberOfBoonsRipped,
                x.pfl.ResurrectionTime,
                x.pfl.BarrierGenerated,
                x.pfl.QuicknessDuration,
                x.pfl.AlacDuration,
                x.pfl.BoonRole,
                x.pfl.Playstyle))
            .ToListAsync();

        var wvwRows = rows.Where(r => r.FightType == 0).ToList();
        var pveRows = rows.Where(r => r.FightType != 0).ToList();

        var wvw = BuildWvwLeaderboardRows(wvwRows);
        var pve = BuildPveLeaderboardRows(pveRows);
        var wvwPlaystyles = BuildPlaystyleLeaderboardGroups(
            wvwRows,
            isWvW: true,
            PlayerFightLogPlaystyleClassifier.WvwPlaystyles,
            BuildWvwLeaderboardRows);
        var pvePlaystyles = BuildPlaystyleLeaderboardGroups(
            pveRows,
            isWvW: false,
            PlayerFightLogPlaystyleClassifier.PvePlaystyles,
            BuildPveLeaderboardRows);

        return Results.Ok(new
        {
            sinceDate = since.ToString("yyyy-MM-dd"),
            untilDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            wvw,
            pve,
            wvwPlaystyles,
            pvePlaystyles,
        });
    }

    private static List<object> BuildWvwLeaderboardRows(IEnumerable<LeaderboardSourceRow> sourceRows)
    {
        var rows = sourceRows.ToList();
        return rows
            .GroupBy(r => r.GuildWarsAccountName)
            .Select(g =>
            {
                var fights = g.ToList();
                return new
                {
                    accountName = g.Key,
                    fights = fights.Count,
                    avgDamage = (long)Math.Round(fights.Average(f => (double)f.Damage), 0),
                    avgDdc = (long)Math.Round(fights.Average(f => (double)f.DamageDownContribution), 0),
                    avgKills = Math.Round(fights.Average(f => (double)f.Kills), 2),
                    avgDowns = Math.Round(fights.Average(f => (double)f.Downs), 2),
                    avgDeaths = Math.Round(fights.Average(f => (double)f.Deaths), 2),
                    avgTimesDowned = Math.Round(fights.Average(f => (double)f.TimesDowned), 2),
                    avgHealing = (long)Math.Round(fights.Average(f => (double)f.Healing), 0),
                    avgCleanses = Math.Round(fights.Average(f => (double)f.Cleanses), 2),
                    avgStrips = Math.Round(fights.Average(f => (double)f.Strips), 2),
                    avgBoonsRipped = Math.Round(fights.Average(f => (double)f.NumberOfBoonsRipped), 2),
                    avgBarrier = (long)Math.Round(fights.Average(f => (double)f.BarrierGenerated), 0),
                };
            })
            .OrderByDescending(x => x.avgDamage)
            .Cast<object>()
            .ToList();
    }

    private static List<object> BuildPveLeaderboardRows(IEnumerable<LeaderboardSourceRow> sourceRows)
    {
        var rows = sourceRows.ToList();
        return rows
            .GroupBy(r => r.GuildWarsAccountName)
            .Select(g =>
            {
                var fights = g.ToList();
                var totalDmg = fights.Sum(f => f.Damage);
                var totalCleave = fights.Sum(f => f.Cleave);
                var totalHealing = fights.Sum(f => f.Healing);
                var totalDurationSec = fights.Sum(f => (double)f.FightDurationInMs) / 1000.0;
                return new
                {
                    accountName = g.Key,
                    fights = fights.Count,
                    dps = totalDurationSec > 0 ? (long)Math.Round(totalDmg / totalDurationSec, 0) : 0L,
                    cleaveDps = totalDurationSec > 0 ? (long)Math.Round(totalCleave / totalDurationSec, 0) : 0L,
                    hps = totalDurationSec > 0 ? (long)Math.Round(totalHealing / totalDurationSec, 0) : 0L,
                    avgDeaths = Math.Round(fights.Average(f => (double)f.Deaths), 2),
                    avgTimesDowned = Math.Round(fights.Average(f => (double)f.TimesDowned), 2),
                    avgResTimeSec = Math.Round(fights.Average(f => (double)f.ResurrectionTime) / 1000.0, 2),
                    avgQuick = Math.Round(fights.Average(f => (double)f.QuicknessDuration), 1),
                    avgAlac = Math.Round(fights.Average(f => (double)f.AlacDuration), 1),
                };
            })
            .OrderByDescending(x => x.dps)
            .Cast<object>()
            .ToList();
    }

    private static IReadOnlyList<object> BuildPlaystyleLeaderboardGroups(
        IEnumerable<LeaderboardSourceRow> rows,
        bool isWvW,
        IReadOnlyList<PlaystyleDefinition> playstyles,
        Func<IEnumerable<LeaderboardSourceRow>, List<object>> rowBuilder)
    {
        var rowList = rows.ToList();
        return playstyles
            .Select(playstyle =>
            {
                var styleRows = rowList
                    .Where(row => EffectivePlaystyle(row, isWvW) == playstyle.Key)
                    .ToList();
                return new
                {
                    key = playstyle.Key,
                    label = playstyle.Label,
                    players = rowBuilder(styleRows)
                };
            })
            .Where(group => group.players.Count > 0)
            .Cast<object>()
            .ToList();
    }

    private static string EffectivePlaystyle(LeaderboardSourceRow row, bool isWvW)
    {
        var playstyle = row.Playstyle ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(playstyle))
        {
            return playstyle;
        }

        var boonRole = row.BoonRole ?? string.Empty;
        return isWvW
            ? PlayerFightLogPlaystyleClassifier.DpsPlaystyle
            : PlayerFightLogPlaystyleClassifier.ResolvePvePlaystyle(boonRole);
    }

    private sealed record LeaderboardSourceRow(
        string GuildWarsAccountName,
        short FightType,
        long FightDurationInMs,
        long Damage,
        long Cleave,
        long DamageDownContribution,
        long Kills,
        long Downs,
        long Deaths,
        int TimesDowned,
        long Healing,
        long Cleanses,
        long Strips,
        long NumberOfBoonsRipped,
        int ResurrectionTime,
        long BarrierGenerated,
        decimal QuicknessDuration,
        decimal AlacDuration,
        string BoonRole,
        string Playstyle);
}
