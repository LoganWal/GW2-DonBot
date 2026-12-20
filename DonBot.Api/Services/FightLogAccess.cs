using System.Security.Claims;
using DonBot.Core.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace DonBot.Api.Services;

internal static class FightLogAccess
{
    internal static ValueTask<object?> PreventResponseCachingAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        return next(context);
    }

    internal static async Task<long[]> GetMemberGuildIdsAsync(
        ClaimsPrincipal user, IUserGuildsService guilds, CancellationToken ct)
    {
        var memberships = await guilds.GetForPrincipalAsync(user, ct) ?? [];
        return memberships.Where(guild => guild.Id is > 0 and <= long.MaxValue)
            .Select(guild => (long)guild.Id)
            .ToArray();
    }

    internal static IQueryable<FightLog> WhereGuildIsVisible(this IQueryable<FightLog> logs, long[] memberGuildIds)
    {
        return logs.Where(log => log.GuildId == -1 || log.GuildId == 0 || memberGuildIds.Contains(log.GuildId));
    }

    internal static async Task<List<GuildOption>> ListMemberGuildsAsync(
        DatabaseContext context, ClaimsPrincipal user, IUserGuildsService guilds, CancellationToken ct)
    {
        var memberships = await guilds.GetForPrincipalAsync(user, ct) ?? [];
        var names = memberships.Where(guild => guild.Id is > 0 and <= long.MaxValue)
            .ToDictionary(guild => (long)guild.Id, guild => guild.Name);
        var ids = names.Keys.ToArray();
        var configuredGuilds = await context.Guild.Where(guild => ids.Contains(guild.GuildId))
            .ToDictionaryAsync(guild => guild.GuildId, guild => guild.GuildName, ct);
        var guildsWithLogs = await context.FightLog.Where(log => ids.Contains(log.GuildId))
            .Select(log => log.GuildId).Distinct().ToListAsync(ct);

        return configuredGuilds.Keys.Union(guildsWithLogs)
            .Select(id => new GuildOption(id.ToString(), configuredGuilds.GetValueOrDefault(id) ?? names[id]))
            .OrderBy(guild => guild.GuildName)
            .ToList();
    }

    internal sealed record GuildOption(string GuildId, string GuildName);
}
