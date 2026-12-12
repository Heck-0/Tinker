using System;
using System.Collections.Generic;
using System.Linq;
using Tinker.Common;
using Xunit;

namespace Tinker.Tests;

/// <summary>content/balance.jsonc (built in as the defaults) and the price formula.</summary>
public class BalanceTests
{
	[Fact]
	public void BuiltInBalanceLoadsWithoutWarnings()
	{
		// The constructor throws if the embedded file has a bad value; the mod would fail to load.
		BalanceConfig b = new BalanceConfig();
		Assert.True(b.Families.Count > 30);
		Assert.InRange(b.StrainFactor, 0.0, 5.0);
	}

	[Fact]
	public void EveryFamilyTheCodeUsesExists()
	{
		BalanceConfig b = new BalanceConfig();
		List<string> used = new List<string>();
		used.AddRange(ExpandedEffects.Entries.Select(e => e.Family));
		used.AddRange(BidirectionalEffects.Entries.Select(e => e.Family));
		used.AddRange(AdvancedEnchantmentEffects.Entries.Select(e => e.Family));
		foreach (string name in new[] { "Sown", "Spiral", "Glam", "Swift", "Sharp", "Vigorous", "Adroit", "Nimble", "Momentum", "Inky" })
		{
			used.Add(EnchantmentEffects.Family(EnchantmentEffects.Key(name)));
		}
		// Families picked in code by name (relic defaults, trigger tiers, card risk families).
		used.AddRange(new[] { "damage", "block", "draw", "energy", "repeat", "scaling", "power", "resource", "generic", "threshold", "drawback",
			"percentage", "protection", "duration", "generation", "selection", "persistentEnergy", "persistentDraw", "persistentGeneration",
			"persistentRepeat", "persistentDefense", "permanentGrowth", "deckRemoval", "orb", "cost",
			"triggerConstant", "triggerTurn", "triggerOccasional", "triggerCombat", "triggerRun" });
		string[] missing = used.Where(f => f != null).Distinct().Where(f => !b.Families.ContainsKey(f)).OrderBy(f => f).ToArray();
		Assert.True(missing.Length == 0, "families missing from balance.jsonc: " + string.Join(", ", missing));
	}

	[Fact]
	public void EnchantmentTableIsComplete()
	{
		BalanceConfig b = new BalanceConfig();
		Assert.Equal(22, b.Enchantments.Count);
		foreach (KeyValuePair<string, EnchantmentOffer> e in b.Enchantments)
		{
			Assert.True(e.Value.Price > 0, e.Key + " has no price");
			Assert.True(e.Value.Amount >= 1, e.Key + " has no amount");
		}
		Assert.Equal(400, b.Enchantments["Instinct"].Price);
		Assert.Null(b.Enchantments["Sharp"].Relic);
	}

	[Fact]
	public void OverrideFileChangesOnlyWhatItNames()
	{
		BalanceConfig b = new BalanceConfig();
		double damageWeight = b.Families["damage"].Weight;
		List<string> warnings = b.ApplyOverrides("{ \"families\": { \"block\": { \"weight\": 2 }, \"nope\": { \"weight\": 1 } }, \"enchantments\": { \"Sharp\": { \"price\": 90 }, \"Nope\": { \"price\": 1 } } }");
		Assert.Equal(2.0, b.Families["block"].Weight);
		Assert.Equal(damageWeight, b.Families["damage"].Weight);
		Assert.Equal(90, b.Enchantments["Sharp"].Price);
		Assert.Equal(2, b.Enchantments["Sharp"].Amount);
		Assert.Contains(warnings, w => w.Contains("\"nope\""));
		Assert.Contains(warnings, w => w.Contains("\"Nope\""));
		Assert.Equal(2, warnings.Count);
	}

	[Fact]
	public void BadOverrideFileIsIgnoredWithAWarning()
	{
		BalanceConfig b = new BalanceConfig();
		List<string> warnings = b.ApplyOverrides("{ not json");
		Assert.Single(warnings);
		Assert.Equal(0.8, b.StrainFactor);
	}

	[Theory]
	[InlineData(0.0, 25, 25)]
	[InlineData(1.0, 25, 68)]
	[InlineData(-50.0, 25, 1)]
	[InlineData(1000.0, 25, int.MaxValue)]
	public void GoldPrice(double exponent, int rate, int gold)
	{
		Assert.Equal(gold, WorkshopPrice.Gold(exponent, rate));
	}

	[Fact]
	public void SmallDamageUpgradeCostsAboutTheRate()
	{
		// +2 damage on a 6-damage card: 25 × e^(0.65 × 2/6) ≈ 31 gold.
		BalanceConfig b = new BalanceConfig();
		double e = UpgradeCost.Exponent(new UpgradeRequest("var:Damage", 6, 2, riskFamily: "damage"), b);
		Assert.Equal(31, WorkshopPrice.Gold(e, 25));
		// Each extra unit costs more; earlier upgrades raise the price.
		double bigger = UpgradeCost.Exponent(new UpgradeRequest("var:Damage", 6, 4, riskFamily: "damage"), b);
		double after = UpgradeCost.Exponent(new UpgradeRequest("var:Damage", 6, 2, existingGain: 2, riskFamily: "damage"), b);
		Assert.True(bigger > e && after > e);
	}

	private static UpgradeRequest Damage(int baseValue, int existing, int units) =>
		new UpgradeRequest("var:Damage", baseValue, units, existingGain: existing, riskFamily: "damage");

	[Fact]
	public void FirstPurchasePaysTheWholeTotal()
	{
		// Claw (3 damage, so the reference floor of 5): +4 at once is 25 × e^(0.65 × 4/5) = 42, as before.
		Assert.Equal(42, UpgradeCost.Price(Damage(3, 0, 4), new BalanceConfig(), 25));
		Assert.Equal(28, UpgradeCost.Price(Damage(3, 0, 1), new BalanceConfig(), 25));
	}

	[Fact]
	public void LaterPurchasesPayOnlyTheDifference()
	{
		// +1 four times on Claw: 28, then the total's growth: 32 − 28, 37 − 32, 42 − 37.
		BalanceConfig b = new BalanceConfig();
		int[] steps = Enumerable.Range(0, 4).Select(existing => UpgradeCost.Price(Damage(3, existing, 1), b, 25)).ToArray();
		Assert.Equal(new[] { 28, 4, 5, 5 }, steps);
	}

	[Theory]
	[InlineData("damage", 3, 10)]
	[InlineData("damage", 12, 7)]
	[InlineData("draw", 2, 5)]
	[InlineData("cost", 3, 3)]
	[InlineData("triggerTurn", 1, 6)]
	[InlineData("scaling", 2, 8)]
	public void BuyingInPiecesCostsTheSameAsAtOnce(string family, int baseValue, int units)
	{
		BalanceConfig b = new BalanceConfig();
		UpgradeRequest R(int existing, int n) => new UpgradeRequest("var:X", baseValue, n, existingGain: existing, riskFamily: family);
		int atOnce = UpgradeCost.Price(R(0, units), b, 25);
		int oneByOne = Enumerable.Range(0, units).Sum(existing => UpgradeCost.Price(R(existing, 1), b, 25));
		int split = UpgradeCost.Price(R(0, units / 2), b, 25) + UpgradeCost.Price(R(units / 2, units - units / 2), b, 25);
		Assert.Equal(atOnce, oneByOne);
		Assert.Equal(atOnce, split);
	}

	[Fact]
	public void TinyStepsCostAtLeastOneGold()
	{
		// A step too small to move the rounded total still costs 1, so buying in pieces is never free; it can cost
		// at most 1 gold per such step more than buying at once.
		BalanceConfig b = new BalanceConfig();
		UpgradeRequest R(int existing, int n) => new UpgradeRequest("var:X", 25, n, existingGain: existing, riskFamily: "percentage");
		int atOnce = UpgradeCost.Price(R(0, 25), b, 25);
		int[] steps = Enumerable.Range(0, 25).Select(existing => UpgradeCost.Price(R(existing, 1), b, 25)).ToArray();
		Assert.All(steps, p => Assert.True(p >= 1));
		Assert.InRange(steps.Sum(), atOnce, atOnce + steps.Length);
	}

	[Theory]
	[InlineData(null, 1.0, 25, 68)]   // not upgraded yet: the whole total
	[InlineData(0.5, 1.0, 25, 27)]    // 68 − 41
	[InlineData(1.0, 1.0, 25, 1)]     // no growth still costs 1
	[InlineData(1.0, 1000.0, 25, int.MaxValue)]
	public void PriceIsTheTotalsDifference(double? before, double after, int rate, int gold)
	{
		Assert.Equal(gold, WorkshopPrice.Difference(before, after, rate));
	}
}
