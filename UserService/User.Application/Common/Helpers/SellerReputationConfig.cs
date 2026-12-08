namespace User.Application.Common.Helpers;

using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using User.Application.Interfaces;
using User.Domain.Constants;

internal static class SellerReputationConfig
{
    internal const string MinRegisterScoreConfigKey = "SELLER_MIN_REPUTATION_REGISTER";
    internal const string DefaultSellerScoreConfigKey = "DEFAULT_SELLER_REPUTATION_SCORE";

    internal static int ParseScore(string? value, int fallback) =>
        int.TryParse(value, out var score) && score is >= ReputationRules.MinScore and <= ReputationRules.MaxScore
            ? score
            : fallback;

    internal static async Task<int> GetMinRegisterScoreAsync(
        IUserDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var value = await dbContext.SystemConfigs
            .AsNoTracking()
            .Where(config => config.ConfigKey == MinRegisterScoreConfigKey && !config.IsDeleted)
            .Select(config => config.ConfigValue)
            .FirstOrDefaultAsync(cancellationToken);

        return ParseScore(value, ReputationRules.DefaultMinScoreToRegisterSeller);
    }

    internal static async Task<int> GetDefaultSellerScoreAsync(
        IUserDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var value = await dbContext.SystemConfigs
            .AsNoTracking()
            .Where(config => config.ConfigKey == DefaultSellerScoreConfigKey && !config.IsDeleted)
            .Select(config => config.ConfigValue)
            .FirstOrDefaultAsync(cancellationToken);

        return ParseScore(value, ReputationRules.DefaultInitialScore);
    }
}
