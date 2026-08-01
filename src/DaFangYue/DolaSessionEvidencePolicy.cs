namespace DaFangYue;

public static class DolaSessionEvidencePolicy
{
	public static bool? ResolveBrowserState(string? state)
	{
		return state switch
		{
			"logged_in" => true,
			"logged_out" => false,
			_ => null
		};
	}
}
