using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tinker.Engine;
using Xunit;

namespace Tinker.Tests;

public class PriceTests
{
	private static Balance Load(string path) => Balance.Parse(File.ReadAllText(path));

	[Fact]
	public void BulkCostsTheSameAsSingles()
	{
		Balance b = Load(Path.Combine(Repo.Root, "content", "balance.jsonc"));
		ValueDef dmg = new ValueDef
		{
			Key = "Damage",
			Sign = 1,
			Base = 6,
			Kind = "damage",
		};
		List<ValueDef> all = new List<ValueDef> { dmg };
		int atOnce = Price.Of(dmg, 4, all, new Dictionary<string, int>(), 1, b, 25);
		int singles = Enumerable
			.Range(0, 4)
			.Sum(i =>
				Price.Of(
					dmg,
					1,
					all,
					i == 0 ? new Dictionary<string, int>() : new Dictionary<string, int> { ["Damage"] = i },
					1,
					b,
					25
				)
			);
		Assert.InRange(singles - atOnce, -3, 3);
	}

	/// <summary>A later unit never costs less than the one before it (the first used to pay ~the rate, the rest ~2 gold each).</summary>
	[Fact]
	public void UnitsNeverGetCheaper()
	{
		Balance b = Load(Path.Combine(Repo.Root, "content", "balance.jsonc"));
		ValueDef dmg = new ValueDef
		{
			Key = "Damage",
			Sign = 1,
			Base = 27,
			Kind = "damage",
		};
		List<ValueDef> all = new List<ValueDef> { dmg };
		int last = 0;
		for (int have = 0; have < 60; have++)
		{
			int unit = Price.Of(
				dmg,
				1,
				all,
				have == 0 ? new Dictionary<string, int>() : new Dictionary<string, int> { ["Damage"] = have },
				1,
				b,
				25
			);
			Assert.True(unit >= last, $"unit {have + 1} costs {unit}, less than unit {have}'s {last}");
			last = unit;
		}
		Assert.InRange(Price.Of(dmg, 1, all, new Dictionary<string, int>(), 1, b, 25), 25, 30);
	}

	[Fact]
	public void StrainRaisesOtherValues()
	{
		Balance b = Load(Path.Combine(Repo.Root, "content", "balance.jsonc"));
		ValueDef dmg = new ValueDef
			{
				Key = "Damage",
				Sign = 1,
				Base = 9,
				Kind = "damage",
			},
			draw = new ValueDef
			{
				Key = "c:draw",
				Sign = 1,
				Base = 1,
				Kind = "draw",
			};
		List<ValueDef> all = new List<ValueDef> { dmg, draw };
		Assert.True(
			Price.Of(draw, 1, all, new Dictionary<string, int> { ["Damage"] = 3 }, 1, b, 25)
				> Price.Of(draw, 1, all, new Dictionary<string, int>(), 1, b, 25)
		);
	}

	/// <summary>A two-way value costs the same either way, going back toward 0 costs the minimum, and it stops at 0.</summary>
	[Fact]
	public void TwoWayPricesBothWays()
	{
		Balance b = Load(Path.Combine(Repo.Root, "content", "balance.jsonc"));
		ValueDef discard = new ValueDef
		{
			Key = "c:discard",
			Sign = -1,
			Base = 1,
			Kind = "drawback",
			TwoWay = true,
		};
		List<ValueDef> all = new List<ValueDef> { discard };
		Dictionary<string, int> none = new Dictionary<string, int>();
		Assert.Equal(Price.Of(discard, 1, all, none, 1, b, 25), Price.Of(discard, -1, all, none, 1, b, 25));
		Assert.Equal(1, Price.Of(discard, 1, all, new Dictionary<string, int> { ["c:discard"] = -2 }, 1, b, 25));
		Assert.Equal(
			Price.Of(discard, -1, all, none, 1, b, 25),
			Price.Of(discard, -2, all, new Dictionary<string, int> { ["c:discard"] = 1 }, 1, b, 25)
		);
		Assert.Equal(1, discard.Room(0));
		Assert.Equal(0, discard.Room(1));
		Assert.Equal(int.MaxValue, discard.Room(0, -1));
		Assert.Equal(0, new ValueDef { Sign = -1, Base = 1 }.Room(0, -1));
	}

	// ------------------------------------------------------------------ [Legacy] old vs new, delete at cutover

	/// <summary>The old engine's hand-written kinds (CardAttributes.RiskFamily overrides), for the comparison only.</summary>
	private static readonly Dictionary<string, string> LegacyOverrides = new Dictionary<string, string>
	{
		["Honing.HoningPower"] = "percentage",
		["SerratedArrows.SerratedArrowsPower"] = "percentage",
		["DislikeYou.DislikeYouPower"] = "percentage",
		["HeavyShot.AimMultiplier"] = "multiplier",
		["KiVerse.KiVersePower"] = "repeat",
		["Motif.MotifPower"] = "persistentRepeat",
		["LostLute.LostLutePower"] = "persistentRepeat",
		["Simpleton.SimpletonPower"] = "persistentRepeat",
		["Compost.Energy"] = "persistentEnergy",
		["Yah.Energy"] = "persistentEnergy",
		["Timber.OnKillDamage"] = "damage",
		["KiChant.Cards"] = "selection",
		["Quietus.QuietusPower"] = "multiplier",
		["Ensemble.Cards"] = "energy",
		["Encore.EncorePower"] = "repeat",
		["BrightenUp.Joy"] = "generation",
		["SelfDeprecate.Joy"] = "generation",
		["Ecstasy.Cards"] = "generation",
		["Dredge.Cards"] = "selection",
		["Seance.Cards"] = "selection",
		["Charge.Cards"] = "selection",
		["GlimpseBeyond.Cards"] = "groupResource",
		["Plot.Cards"] = "groupResource",
		["Demesne.Cards"] = "persistentEnergy",
		["Voltaic.CalculationBase"] = "orb",
		["Voltaic.CalculationExtra"] = "multiplier",
		["WellLaidPlans.RetainAmount"] = "selection",
		["Feral.FeralPower"] = "persistentRepeat",
		["BeatIntoShape.CalculationBase"] = "resource",
		["Blur.Blur"] = "duration",
		["Equilibrium.Equilibrium"] = "duration",
		["Colossus.Colossus"] = "duration",
		["ConsumingShadow.ConsumingShadowPower"] = "persistentRepeat",
		["GeneticAlgorithm.Increase"] = "permanentGrowth",
		["TheScythe.Increase"] = "permanentGrowth",
		["BeatDown.Cards"] = "autoPlay",
		["Catastrophe.Cards"] = "autoPlay",
		["Afterimage.AfterimagePower"] = "persistentDefense",
		["Metallicize.MetallicizePower"] = "persistentDefense",
		["Plating.PlatingPower"] = "persistentDefense",
	};

	private static string LegacyName(string name) =>
		name switch
		{
			"Damage" or "OstyDamage" => "damage",
			"ExtraDamage" or "CalculationExtra" => "multiplier",
			"Block" => "block",
			"Cards" => "draw",
			"Energy" => "energy",
			"Skills"
			or "Repeat"
			or "HitCount"
			or "Replay"
			or "BurstPower"
			or "DoubleTapPower"
			or "EchoForm"
			or "Attacks"
			or "AmplifyPower" => "repeat",
			"Loop" or "FocusPower" or "DexterityPower" or "StrengthPower" => "scaling",
			"Summon" or "MaxHp" or "Stars" or "Forge" or "Gold" or "Heal" => "resource",
			"IntangiblePower" => "intangible",
			_ => name.EndsWith("Power", StringComparison.Ordinal) ? "power" : "generic",
		};

	/// <summary>Differences reviewed and kept: the old engine was inconsistent here.</summary>
	private static readonly HashSet<string> AcceptedDifferences = new HashSet<string>
	{
		"UnmovableMountainRune.AfterimagePower", // the old engine priced Afterimage as persistentDefense on the game's card only
	};

	/// <summary>[Legacy] +1 on a fresh item, old kind vs new kind; values more than 2× apart must be in balance.jsonc "exceptions".</summary>
	[SkippableTheory, Trait("Legacy", "cutover")]
	[InlineData("rules.tsv", false)]
	[InlineData("rules_hextech.tsv", true)]
	public void PricesWithinTwiceOfLegacy(string file, bool mods)
	{
		Skip.If(Repo.GameDll == null || (mods && Repo.HextechDll == null), "game or mod not installed");
		Balance oldB = Balance.Parse(
			File.ReadAllText(Path.Combine(Repo.Root, "legacy", "balance.jsonc"))
				.Replace("\"families\"", "\"kinds\"")
				.Replace("referenceFloor", "floor")
		);
		Balance newB = Load(Path.Combine(Repo.Root, "content", "balance.jsonc"));
		Dictionary<(string, string), string[]> legacy = File.ReadAllLines(Repo.Data(file))
			.Skip(1)
			.Select(l => l.Split('\t'))
			.Where(r => r.Length > 5)
			.ToDictionary(r => (r[1], r[2]));
		GameDll dll = mods ? new GameDll(Repo.GameDll, Repo.HextechDll) : new GameDll(Repo.GameDll);
		List<string> report = new List<string> { "item\tvalue\told kind\tnew kind\told\tnew\tratio" };
		List<string> outliers = new List<string>();
		foreach ((string kind, var type) in dll.Items(mods))
		{
			ItemCode item = dll.ItemFor(type);
			foreach (
				ValueDef v in Values
					.Discover(item, dll.PowerType, dll.PowerCode, newB.Exceptions)
					.Where(v => !v.Key.StartsWith("c:") && v.Step == 1)
			)
			{
				if (!legacy.TryGetValue((type.Name, v.Key), out string[] r) || r[4] == "0")
				{
					continue;
				}
				string oldKind =
					LegacyOverrides.TryGetValue(type.Name + "." + v.Key, out string o) ? o
					: v.Sign < 0 ? (r[5] == "every N / threshold" ? "threshold" : "drawback")
					: r.Length > 6 && r[6] != "" ? r[6]
					: r.Length > 7 && r[7] != "" ? r[7]
					: mods && r[3] == "DynamicVar" && v.Key.EndsWith("Percent") ? "percentage"
					: LegacyName(v.Key);
				int was = Price.Gold(
					Price.Risk(
						oldB.Kinds.TryGetValue(oldKind, out Curve c) ? c : oldB.For("generic"),
						1,
						(double)Math.Abs(v.Base)
					),
					25
				);
				int now = Price.Of(v, 1, new[] { v }, new Dictionary<string, int>(), 1, newB, 25);
				double ratio = (double)now / was;
				report.Add($"{type.Name}\t{v.Key}\t{oldKind}\t{v.Kind}\t{was}\t{now}\t{ratio:0.00}");
				if (
					(ratio > 2 || ratio < 0.5)
					&& !newB.Exceptions.ContainsKey(type.Name + "." + v.Key)
					&& !AcceptedDifferences.Contains(type.Name + "." + v.Key)
				)
				{
					outliers.Add($"{type.Name}.{v.Key}: {oldKind} {was} → {v.Kind} {now}");
				}
			}
		}
		File.WriteAllLines(Repo.Data("price_compare_" + (mods ? "hextech" : "game") + ".tsv"), report);
		Assert.True(
			outliers.Count == 0,
			$"{outliers.Count} values priced more than 2× off the old engine (add to balance.jsonc exceptions):\n"
				+ string.Join("\n", outliers)
		);
	}
}
