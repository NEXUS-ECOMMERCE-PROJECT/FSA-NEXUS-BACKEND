namespace User.Application.Common.Helpers;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using User.Application.Interfaces;
using User.Domain.Constants;
using User.Domain.Entities;

internal static class InitialBuyerReputation
{
    internal const string ConfigKey = "DEFAULT_REPUTATION_SCORE";

    internal static int ParseScore(string? value) =>
        int.TryParse(value, out var score) && score is >= ReputationRules.MinScore and <= ReputationRules.MaxScore
            ? score
            : ReputationRules.DefaultInitialScore;

    internal static async Task<ReputationScore> CreateAsync(
        IUserDbContext dbContext, Guid userId, CancellationToken cancellationToken)
    {
        var value = await dbContext.SystemConfigs
            .AsNoTracking()
            .Where(config => config.ConfigKey == ConfigKey && !config.IsDeleted)
            .Select(config => config.ConfigValue)
            .FirstOrDefaultAsync(cancellationToken);

        var reputation = ReputationScore.CreateDefault(userId);
        reputation.CurrentScore = ParseScore(value);
        reputation.TrustLevel = ReputationRules.CalculateTrustLevel(reputation.CurrentScore);
        return reputation;
    }
}
