using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using Tinker.Engine;
using Tinker.Game;

namespace Tinker;

/// <summary>Tinker: upgrade cards, relics and enchantments with gold. See docs/ENGINE.md.</summary>
[ModInitializer("Initialize")]
public static class Entry
{
	public const string Version = "2.0.1";

	public static readonly Harmony Harmony = new Harmony("tinker");

	private static string Dir => Path.GetDirectoryName(typeof(Entry).Assembly.Location) ?? ".";

	/// <summary>balance.jsonc built into the DLL.</summary>
	public static string DefaultBalance => Text.File("balance.jsonc")?.ToJsonString() ?? "{}";

	/// <summary>The copy next to the DLL, whose entries override the built-in ones, or null.</summary>
	public static string OverrideBalance =>
		File.Exists(Path.Combine(Dir, "balance.jsonc")) ? File.ReadAllText(Path.Combine(Dir, "balance.jsonc")) : null;

	public static Balance LocalBalance()
	{
		Balance b = Balance.Parse(DefaultBalance);
		try
		{
			return OverrideBalance == null ? b : Balance.Parse(OverrideBalance, b);
		}
		catch (Exception ex)
		{
			Log.Warn("balance.jsonc next to the DLL is unreadable; using the built-in prices. " + ex.Message);
			return b;
		}
	}

	public static void Initialize()
	{
		Catalog.Balance = LocalBalance();
		Catalog.Multipliers = (Text.File("multipliers.jsonc") as JsonArray ?? new JsonArray())
			.Select(r => new MultiplierRow(
				(string)r["item"],
				(string)r["in"],
				(string)r["call"],
				(string)r["arg"],
				(int)r["nth"],
				(string)r["phrase"]
			))
			.ToList();
		Catalog.Directions = Direction.Table(Text.File("directions.jsonc")?.ToJsonString());
		Store.Register();
		foreach (
			Type t in AccessTools
				.GetTypesFromAssembly(typeof(Entry).Assembly)
				.Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0)
		)
		{
			try
			{
				Harmony.CreateClassProcessor(t).Patch();
			}
			catch (Exception ex)
			{
				Log.Warn($"Could not apply {t.Name}: {ex.GetBaseException().Message}");
			}
		}
		BaseLib.Config.ModConfigRegistry.Register("tinker", new Settings());
		Log.Info("Loaded " + Version + ".");
	}
}

public static class Log
{
	public static void Info(string m) => GD.Print("[Tinker] " + m);

	public static void Warn(string m) => GD.PushWarning("[Tinker] " + m);

	public static void Error(string m) => GD.PushError("[Tinker] " + m);
}
