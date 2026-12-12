using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BaseLib.Patches.Saves;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Random;

namespace Tinker.Relic;

public static class Store
{
	/// <summary>
	/// Up to 1.8.0, relicupgrader_roulette_v2 held each run's frozen relic settings (only the upgrade difficulty,
	/// since removed). The key stays registered, always empty, so runs saved by either version keep loading;
	/// what an older save has in it is ignored.
	/// </summary>
	private const string EmptyRunRules = "{\"Version\":2}";

	private static readonly ConditionalWeakTable<RelicModel, RelicState> Relics = new ConditionalWeakTable<RelicModel, RelicState>();

	public static RelicState For(RelicModel relic)
	{
		return Relics.GetValue(relic, (RelicModel _) => new RelicState());
	}

	private static string SavePlayer(Player p)
	{
		return EmptyRunRules;
	}

	private static void RestorePlayer(Player p, string? json)
	{
	}

	public static void Initialize()
	{
		if (!ExtendedSaveTypes.RegisterSavedValue("relicupgrader_state_v1", (RelicModel r) => For(r).ToJson(), delegate(RelicModel r, string? json)
		{
			Restore(r, json);
		}, delegate(string json, PacketWriter writer)
		{
			writer.WriteString(json);
		}, (PacketReader reader) => reader.ReadString()) || !ExtendedSaveTypes.RegisterSavedValue<Player, string>("relicupgrader_roulette_v2", SavePlayer, RestorePlayer, delegate(string json, PacketWriter writer)
		{
			writer.WriteString(json);
		}, (PacketReader reader) => reader.ReadString()))
		{
			throw new InvalidOperationException("BaseLib could not register Tinker's relic saves");
		}
	}

	public static void Restore(RelicModel relic, string? json)
	{
		RelicState relicState = RelicState.FromJson(json);
		foreach (KeyValuePair<string, UpgradeLedger> upgrade in relicState.Upgrades)
		{
			upgrade.Deconstruct(out var key, out var value);
			string key2 = key;
			UpgradeLedger upgradeLedger = value;
			RelicAttribute relicAttribute = Catalog.Find(relic, key2);
			if (relicAttribute == null || relicAttribute.Direction != upgradeLedger.Direction || !relic.DynamicVars.TryGetValue(key2, out DynamicVar value2))
			{
				throw new FormatException("Unknown upgraded relic attribute " + key2);
			}
			// The cost category only prices future purchases: a save from before a category change takes the current one.
			upgradeLedger.Family = relicAttribute.Family;
			decimal after = relicAttribute.After(upgradeLedger.Reference, upgradeLedger.Gain);
			if (after < Math.Min(relicAttribute.Minimum, upgradeLedger.Reference) || after > Math.Max(relicAttribute.Maximum, upgradeLedger.Reference))
			{
				throw new FormatException("Out-of-range relic attribute " + key2);
			}
			value2.BaseValue = after;
		}
		Relics.Remove(relic);
		Relics.Add(relic, relicState);
	}

	/// <summary>A Workshop purchase: raises (or lowers) the relic's value by <paramref name="units"/> and records it.</summary>
	public static void Upgrade(RelicModel relic, RelicAttribute attribute, int units)
	{
		if (!relic.IsMutable || !Catalog.For(relic).Contains(attribute) || units < 1 || units > attribute.Limit(relic))
		{
			throw new InvalidOperationException("Invalid relic upgrade");
		}
		RelicState relicState = For(relic);
		if (!relicState.Upgrades.TryGetValue(attribute.Key, out UpgradeLedger value))
		{
			value = new UpgradeLedger
			{
				Reference = attribute.Value(relic),
				Direction = attribute.Direction,
				Family = attribute.Family
			};
			relicState.Upgrades[attribute.Key] = value;
		}
		value.Gain += units;
		relic.DynamicVars[attribute.Key].BaseValue = attribute.After(value.Reference, value.Gain);
	}
}
