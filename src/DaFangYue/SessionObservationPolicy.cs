using System.Collections.Generic;
using System.Linq;

namespace DaFangYue;

public static class SessionObservationPolicy
{
	public static bool? Resolve(IEnumerable<bool?> observations, int requiredLoggedOutConfirmations)
	{
		var samples = observations.ToList();
		if (samples.Any(sample => sample == true)) return true;
		if (samples.Count(sample => sample == false) >= requiredLoggedOutConfirmations) return false;
		return null;
	}
}
