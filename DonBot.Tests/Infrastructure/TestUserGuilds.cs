using System.Security.Claims;
using DonBot.Api.Services;

namespace DonBot.Tests.Infrastructure;

internal sealed class TestUserGuilds(params long[] guildIds) : IUserGuildsService
{
    private readonly DiscordUserGuild[] _guilds = guildIds
        .Select(id => new DiscordUserGuild((ulong)id, $"Guild {id}", null, false, 0))
        .ToArray();

    public Task<IReadOnlyList<DiscordUserGuild>?> GetForPrincipalAsync(ClaimsPrincipal user, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DiscordUserGuild>?>(_guilds);

    public Task<IReadOnlyList<DiscordUserGuild>?> GetUserGuildsAsync(ulong discordId, string accessToken, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DiscordUserGuild>?>(_guilds);

    public Task<bool> IsMemberAsync(ClaimsPrincipal user, ulong guildId, CancellationToken ct) =>
        Task.FromResult(_guilds.Any(guild => guild.Id == guildId));

    public Task<bool> HasAdministratorAsync(ClaimsPrincipal user, ulong guildId, CancellationToken ct) =>
        Task.FromResult(false);
}
