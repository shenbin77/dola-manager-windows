using System;

namespace DaFangYue;

public static class QuotaObservationPolicy
{
    public static readonly TimeSpan FreshEvidenceWindow = TimeSpan.FromMinutes(15);

    public static int ResolveRawPlatformRemaining(
        int cachedRemaining,
        DateTime? confirmedAt,
        bool ledgerExhaustedToday,
        DateTime now)
    {
        if (ledgerExhaustedToday) return 0;
        if (cachedRemaining >= 0 && confirmedAt?.Date == now.Date) return cachedRemaining;
        return -1;
    }

    public static bool IsFreshPlatformEvidence(DateTime? checkedAt, DateTime now) =>
        checkedAt.HasValue
        && checkedAt.Value.Date == now.Date
        && now - checkedAt.Value >= TimeSpan.Zero
        && now - checkedAt.Value <= FreshEvidenceWindow;
}
