using PcDoctor.Core.Diagnostics;
using static PcDoctor.Core.Tests.Fakes.FakeCheck;

namespace PcDoctor.Core.Tests.Diagnostics;

public class HealthScoreCalculatorTests
{
    [Fact]
    public void NoProblems_Gives100()
    {
        var score = HealthScoreCalculator.Calculate(
        [
            Result(CheckCategory.Cpu, Severity.Ok),
            Result(CheckCategory.Memory, Severity.Ok),
            Result(CheckCategory.EventLog, Severity.Info),
        ]);

        Assert.Equal(100, score.Value);
        Assert.Equal(Severity.Ok, score.Severity);
    }

    [Fact]
    public void EmptyResults_Gives100()
    {
        Assert.Equal(100, HealthScoreCalculator.Calculate([]).Value);
    }

    [Fact]
    public void Warning_SubtractsWarningPenalty()
    {
        var score = HealthScoreCalculator.Calculate([Result(CheckCategory.Memory, Severity.Warning)]);

        Assert.Equal(100 - HealthScoreCalculator.WarningPenalty, score.Value);
        Assert.Equal(Severity.Ok, score.Severity);
    }

    [Fact]
    public void Critical_CapsScoreBelowGood()
    {
        var score = HealthScoreCalculator.Calculate([Result(CheckCategory.Storage, Severity.Critical)]);

        Assert.Equal(HealthScoreCalculator.MaxScoreWithCritical, score.Value);
        Assert.NotEqual(Severity.Ok, score.Severity);
    }

    [Fact]
    public void PenaltyPerCategory_IsCapped()
    {
        var manyWarnings = Enumerable.Repeat(Result(CheckCategory.EventLog, Severity.Warning), 20);

        var score = HealthScoreCalculator.Calculate(manyWarnings);

        Assert.Equal(100 - HealthScoreCalculator.MaxPenaltyPerCategory, score.Value);
    }

    [Fact]
    public void ProblemsInManyCategories_CanReachCritical()
    {
        var results = Enum.GetValues<CheckCategory>().Select(c => Result(c, Severity.Critical));

        var score = HealthScoreCalculator.Calculate(results);

        Assert.Equal(Severity.Critical, score.Severity);
        Assert.InRange(score.Value, 0, 49);
    }
}
