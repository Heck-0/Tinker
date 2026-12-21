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
}
