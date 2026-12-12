using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

namespace Tinker.Relic;

public static class ModEntry
{
	public static void Initialize()
	{
		Store.Initialize();
		Text.Install();
		Lang.OnLanguageSet(manager => Text.Install(manager));
		// Shared Harmony instance, patching only this half's namespace.
		Patching.PatchNamespace("Tinker.Relic", "[Tinker Relic] ");
		GD.Print("[Tinker Relic] Loaded; relic values come from the rule engine, with ", Catalog.OverrideCount, " overrides.");
	}
}
