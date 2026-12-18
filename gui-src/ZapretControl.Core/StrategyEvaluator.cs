namespace ZapretControl.Core;

/// <summary>Сопоставляет способы с последними известными результатами и выбирает рекомендуемый.</summary>
public static class StrategyEvaluator
{
    public static StrategyBoard Evaluate(IReadOnlyList<Strategy> strategies, ReportSnapshot snapshot)
    {
        var latestPath = snapshot.LatestReport?.FilePath;
        var preliminary = strategies.Select(strategy =>
        {
            snapshot.LatestByStrategy.TryGetValue(strategy.FileName, out var result);
            return new StrategyEvaluation
            {
                Strategy = strategy,
                Result = result,
                FoundInLatestReport = result?.ReportFilePath != null
                                      && latestPath != null
                                      && string.Equals(result.ReportFilePath, latestPath, StringComparison.OrdinalIgnoreCase)
            };
        }).ToList();

        var candidates = preliminary
            .Where(e => e.Result != null && e.Result.Health != StrategyHealth.LaunchFailed)
            .ToList();
        var eligible = candidates.Where(e => !e.Strategy.IsNotRecommended).ToList();
        if (eligible.Count == 0)
        {
            eligible = candidates;
        }

        var recommended = eligible
            .OrderByDescending(e => e.Result!.HttpOk)
            .ThenByDescending(e => e.Result!.PingOk)
            .ThenByDescending(e => e.FoundInLatestReport)
            .ThenBy(e => e.Strategy.SortIndex)
            .FirstOrDefault();

        return new StrategyBoard
        {
            Evaluations = preliminary
                .Select(e => new StrategyEvaluation
                {
                    Strategy = e.Strategy,
                    Result = e.Result,
                    FoundInLatestReport = e.FoundInLatestReport,
                    IsRecommended = recommended != null
                                    && e.Strategy.FileName.Equals(recommended.Strategy.FileName, StringComparison.OrdinalIgnoreCase)
                })
                .ToList(),
            RecommendedStrategyFileName = recommended?.Strategy.FileName
        };
    }
}
