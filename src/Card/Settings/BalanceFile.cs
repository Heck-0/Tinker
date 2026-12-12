using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Tinker.Card;

internal static class BalanceFile
{
	public const string FileName = "balance.jsonc";

	public static BalanceConfig Current { get; private set; } = new BalanceConfig();

	public static string Path => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(BalanceFile).Assembly.Location) ?? ".", FileName);

	public static string Reload()
	{
		BalanceConfig balanceConfig = new BalanceConfig();
		string path = Path;
		if (!File.Exists(path))
		{
			Current = balanceConfig;
			ModEntry.Warn("No balance.jsonc next to the mod; using the defaults.");
			return "No balance.jsonc: defaults.";
		}
		List<string> list;
		try
		{
			list = balanceConfig.ApplyOverrides(File.ReadAllText(path));
		}
		catch (Exception ex)
		{
			list = new List<string> { "could not be read: " + ex.Message };
		}
		Current = balanceConfig;
		foreach (string item in list)
		{
			ModEntry.Warn("balance.jsonc: " + item);
		}
		ModEntry.Info("Balance loaded:" + Environment.NewLine + Describe(balanceConfig));
		if (list.Count != 0)
		{
			return $"Balance reloaded with {list.Count} warning(s); bad values are ignored (see the log).";
		}
		return "Balance reloaded without warnings (details in the log).";
	}

	public static string Describe(BalanceConfig config)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append($"  strain {config.StrainFactor:0.##}");
		foreach (KeyValuePair<string, AttributeBalance> family in config.Families)
		{
			AttributeBalance value = family.Value;
			stringBuilder.Append(Environment.NewLine).Append($"  {family.Key,-9} peso {value.Weight:0.##}, curva {value.Curve:0.##}, suelo {value.ReferenceFloor:0.##}");
		}
		return stringBuilder.ToString();
	}
}
