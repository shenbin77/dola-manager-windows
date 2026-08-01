namespace DaFangYue;

public enum TaskAttemptMatch
{
    DifferentAttempt,
    ResumeExisting,
    IdentityConflict
}

public static class TaskAttemptContract
{
    public static TaskAttemptMatch Compare(VideoTask existing, VideoTask incoming)
    {
        if (!string.Equals(existing.AttemptIdentity, incoming.AttemptIdentity, System.StringComparison.OrdinalIgnoreCase))
            return TaskAttemptMatch.DifferentAttempt;

        var promptMatches = string.IsNullOrWhiteSpace(existing.PromptDigest)
            || string.Equals(existing.PromptDigest, incoming.PromptDigest, System.StringComparison.OrdinalIgnoreCase);
        var durationMatches = string.Equals(existing.Duration, incoming.Duration, System.StringComparison.OrdinalIgnoreCase);
        var ratioMatches = string.Equals(existing.Ratio, incoming.Ratio, System.StringComparison.OrdinalIgnoreCase);
        return promptMatches && durationMatches && ratioMatches
            ? TaskAttemptMatch.ResumeExisting
            : TaskAttemptMatch.IdentityConflict;
    }
}
