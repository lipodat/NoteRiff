namespace Noteriff.Core.Practice;

public enum BendIssue { Unclear, Attack, Opening, TooLow, TooHigh, Hold, Release, Companion }

public readonly record struct BendAssessment(int Stage, BendIssue Issue, double? ErrorCents = null,
    double? ToleranceCents = null, int? StringNumber = null)
{
    internal static BendAssessment AtPitch(int stage, IReadOnlyList<double> targets, double error, double tolerance, bool matched)
    {
        var issue = matched ? BendIssue.Hold : stage == 0 ? BendIssue.Opening
            : targets[stage] < targets[stage - 1] ? BendIssue.Release
            : error < 0 ? BendIssue.TooLow : BendIssue.TooHigh;
        return new BendAssessment(stage, issue, error * 100, tolerance);
    }
}
