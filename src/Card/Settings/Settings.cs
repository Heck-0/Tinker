namespace Tinker.Card;

internal static class Settings
{
	public static CardSettings Local { get; } = CardSettings.Default();

	/// <summary>Co-op: the host's settings while in their run, or null.</summary>
	public static CardSettings HostOverride { get; set; }

	public static CardSettings Active => HostOverride ?? Local;

	/// <summary>The price table (balance.jsonc).</summary>
	public static BalanceConfig Balance => BalanceFile.Current;

	public static void LocalChanged()
	{
		Local.Sanitize();
	}
}
