using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Common.Rules;

/// <summary>One IL instruction, reduced to what the rules need. Built by an adapter (Harmony in game, Cecil in tools).</summary>
public sealed class Instr
{
	/// <summary>Opcode name, as IL spells it: "ldstr", "callvirt", "blt.s", ...</summary>
	public string Op = "";

	/// <summary>ldstr text; for ldfld/stfld/ldsfld the field name; for ldarg the parameter name.</summary>
	public string Str;

	/// <summary>Integer / float constant (ldc.*).</summary>
	public double? Num;

	/// <summary>Called method or accessed field: declaring type name (no namespace, no generic arity).</summary>
	public string Type;

	/// <summary>Called method name.</summary>
	public string Method;

	/// <summary>Generic method arguments' type names (e.g. PowerCmd.Apply&lt;StrengthPower&gt; = ["StrengthPower"]).</summary>
	public string[] GenericArgs = Array.Empty<string>();

	/// <summary>Called method's parameter type names.</summary>
	public string[] ParamTypes = Array.Empty<string>();

	/// <summary>Branch target, as an index into the same method's instructions.</summary>
	public int? Target;

	/// <summary>ldloc / stloc / ldloca: the local variable's index.</summary>
	public int? Local;

	/// <summary>Values popped and pushed (for finding a call's arguments).</summary>
	public int Pops;

	public int Pushes;

	public bool IsCall => Op == "call" || Op == "callvirt" || Op == "newobj";

	public override string ToString() => Op + " " + (Method != null ? Type + "::" + Method : Str ?? Num?.ToString() ?? "");
}

/// <summary>A method body: its name (e.g. "OnUpgrade", "get_FooThreshold", "MoveNext" of an async OnPlay) and instructions.</summary>
public sealed class MethodCode
{
	public string Name = "";

	/// <summary>For a compiler-generated state machine or closure: the method it belongs to (e.g. "OnPlay").</summary>
	public string Owner = "";

	public List<Instr> Body = new List<Instr>();
}

/// <summary>A value on a card or relic, as its CanonicalVars declare it.</summary>
public sealed class VarInfo
{
	public string Name = "";

	/// <summary>The DynamicVar class name: "DamageVar", "PowerVar", "DynamicVar", ...</summary>
	public string Class = "";

	/// <summary>For PowerVar&lt;T&gt;: T's name.</summary>
	public string Power;
}

/// <summary>
/// A card or relic class's code: every method of the class and its nested (compiler-generated) types, and for a
/// mod's class also those of its base classes from the same mod (mods often keep the logic in a shared base).
/// </summary>
public sealed class ItemCode
{
	public string Name = "";

	/// <summary>From a mod, not the game: the name rule for plain values applies (see <see cref="RuleEngine.NameSign"/>).</summary>
	public bool Modded;

	public List<MethodCode> Methods = new List<MethodCode>();

	public List<VarInfo> Vars = new List<VarInfo>();
}

/// <summary>A rule's answer: +1 higher is better, -1 lower is better, 0 don't upgrade; and which rule decided.</summary>
public readonly record struct Verdict(int Sign, string Why);

/// <summary>
/// The generic upgrade rules: from a card's or relic's own code, which way each of its values should be upgraded.
/// Works on compiled IL (not decompiled source), so it follows game updates; tools/tests checks it on the game.
/// Rules, first match wins:
/// <list type="number">
/// <item>derived: computed values (CalculatedDamage, ...) are never upgraded.</item>
/// <item>not read: the code never touches the value (it only shows in the text).</item>
/// <item>only on pickup: a relic reads it only when obtained (AfterObtained), so a later upgrade does nothing.</item>
/// <item>upgrade: the game's own OnUpgrade raises (+1) or lowers (-1) it (cards).</item>
/// <item>every N / threshold: it divides something (x % N, x / N) or is a *Threshold property: -1.</item>
/// <item>hurts you: named Lose*, passed to PlayerCmd.Lose*, or the amount of damage dealt to the owner: -1.</item>
/// <item>name (mods only): a plain DynamicVar's name, e.g. HealPercent +1, TurnsNeeded -1 (see <see cref="NameSign"/>).</item>
/// <item>subtracted (x - N) or compared (x &gt;= N, not a loop counter): 0, a cost or a limit can't be told apart.</item>
/// <item>type: Damage, Block, Cards, Energy, Heal, Gold, ... +1; HpLoss -1.</item>
/// <item>power: a buff applied to yourself or a debuff to enemies +1, the reverse -1.</item>
/// </list>
/// </summary>
public static class RuleEngine
{
	public static readonly IReadOnlyDictionary<string, int> TypeSign = new Dictionary<string, int>
	{
		["DamageVar"] = 1, ["BlockVar"] = 1, ["CardsVar"] = 1, ["EnergyVar"] = 1, ["HealVar"] = 1, ["GoldVar"] = 1,
		["MaxHpVar"] = 1, ["StarsVar"] = 1, ["ForgeVar"] = 1, ["SummonVar"] = 1, ["OstyDamageVar"] = 1,
		["ExtraDamageVar"] = 1, ["HitCountVar"] = 1, ["RepeatVar"] = 1, ["HpLossVar"] = -1,
		["CalculationBaseVar"] = 1, ["CalculationExtraVar"] = 1
	};

	/// <summary>
	/// Values an opcode pops / pushes, from its StackBehaviour names (same in System.Reflection.Emit and Cecil).
	/// Varpop / Varpush (calls, ret) return -1: the adapter works those out from the method's signature.
	/// </summary>
	public static int StackCount(string behaviour)
	{
		switch (behaviour)
		{
		case "Pop0":
		case "Push0":
			return 0;
		case "Varpop":
		case "Varpush":
			return -1;
		case "Push1_push1":
		case "Pop1_pop1":
		case "Popi_pop1":
		case "Popi_popi":
		case "Popi_popi8":
		case "Popi_popr4":
		case "Popi_popr8":
		case "Popref_pop1":
		case "Popref_popi":
			return 2;
		case "Popi_popi_popi":
		case "Popref_popi_popi":
		case "Popref_popi_popi8":
		case "Popref_popi_popr4":
		case "Popref_popi_popr8":
		case "Popref_popi_popref":
		case "Popref_popi_pop1":
			return 3;
		default:
			return 1;
		}
	}

	private static readonly HashSet<string> Derived = new HashSet<string> { "CalculatedDamageVar", "CalculatedBlockVar", "IfUpgradedVar" };

	/// <summary>Formula parts the game's calculated damage / block read by name, outside the card's own code.</summary>
	private static readonly HashSet<string> ReadByFormula = new HashSet<string> { "CalculationBaseVar", "CalculationExtraVar", "ExtraDamageVar" };

	private const string VarSet = "DynamicVarSet";

	/// <param name="powerType">+1 buff, -1 debuff, 0 unknown, for a power class name.</param>
	public static Verdict Decide(ItemCode item, VarInfo v, Func<string, int> powerType)
	{
		if (Derived.Contains(v.Class))
		{
			return new Verdict(0, "derived");
		}
		HashSet<string> names = new HashSet<string>(item.Vars.Select(x => x.Name));
		List<Read> reads = Reads(item, names).Where(r => r.Var == v.Name).ToList();
		if (!ReadByFormula.Contains(v.Class) && reads.All(r => r.Method.Name == "OnUpgrade"))
		{
			return new Verdict(0, "not read");
		}
		// Relics: used only when picked up (AfterObtained, or its async body), so upgrading it later changes nothing.
		List<Read> uses = reads.Where(r => r.Method.Name != "OnUpgrade").ToList();
		if (uses.Count > 0 && uses.All(r => r.Method.Owner == "AfterObtained" || r.Method.Name == "AfterObtained"))
		{
			return new Verdict(0, "only on pickup");
		}
		int upgrade = UpgradeSign(item, names, v.Name);
		if (upgrade != 0)
		{
			return new Verdict(upgrade, "upgrade");
		}
		if (reads.Any(r => NextOp(r, IsDivide)) || reads.Any(r => r.Method.Name.StartsWith("get_", StringComparison.Ordinal) && r.Method.Name.EndsWith("Threshold", StringComparison.Ordinal)))
		{
			return new Verdict(-1, "every N / threshold");
		}
		if (v.Name.StartsWith("Lose", StringComparison.Ordinal) || reads.Any(HurtsOwner))
		{
			return new Verdict(-1, "hurts you");
		}
		// Mods often use plain DynamicVar("HealPercent", ...) where the game uses a typed value (HealVar); the name then
		// says which way is better. The game's own plain values were reviewed by hand (overrides), so this is mods only.
		if (item.Modded && v.Class == "DynamicVar")
		{
			// A plain value used as a power's amount (Apply<WeakPower>(enemies, DynamicVars["Weak"]...)) is a power value.
			foreach (Read r in uses)
			{
				(string applied, string on) = AppliedPower(r);
				int kind = (applied == null) ? 0 : powerType(applied);
				if (kind != 0 && on != "?")
				{
					bool good = (kind == 1) == (on == "self");
					return new Verdict(good ? 1 : -1, "power amount (" + applied + " on " + on + ")");
				}
			}
			// The factor or bonus a damage hook returns for an enemy's hit (on you): smaller is better, whatever the name.
			if (uses.Count > 0 && uses.All(r => IsDamageTaken(item, r)))
			{
				return new Verdict(-1, "damage you take");
			}
			int byName = NameSign(v.Name);
			if (byName != 0)
			{
				return new Verdict(byName, "name");
			}
		}
		if (reads.Any(r => NextOp(r, IsSubtract)))
		{
			return new Verdict(0, "subtracted (cost or discount?)");
		}
		if (reads.Any(IsCompared))
		{
			return new Verdict(0, "compared (threshold or limit?)");
		}
		if (TypeSign.TryGetValue(v.Class, out int sign))
		{
			return new Verdict(sign, "type");
		}
		if (v.Power != null)
		{
			int kind = powerType(v.Power);
			string target = PowerTarget(item, v.Power);
			if (kind != 0 && target != null)
			{
				bool good = (kind == 1) == (target == "self");
				return new Verdict(good ? 1 : -1, "power (" + (kind == 1 ? "buff" : "debuff") + " on " + target + ")");
			}
			return new Verdict(0, kind != 0 ? "power (target unclear)" : "power (type unclear)");
		}
		return new Verdict(0, "unknown");
	}

	// ------------------------------------------------------------------ rule: a plain value's name (mods)

	/// <summary>Words that mark a requirement or a cost: fewer is better.</summary>
	private static readonly string[] WorseWords = { "Needed", "Required", "Threshold", "Interval", "Cooldown", "Delay", "Lost", "Loss", "Penalty" };

	/// <summary>Words that mark something you get: more is better.</summary>
	private static readonly string[] BetterWords =
	{
		"Percent", "Multiplier", "Bonus", "Count", "Replays", "Repeat", "Times", "Stacks", "Charges", "Chance", "Heal", "Hp",
		"Plating", "Lightning", "Orbs", "Slots", "Arrows", "Souls", "Shivs", "Stars", "Forge", "Summon", "Gain", "Damage",
		"Block", "Energy", "Gold", "Cards", "Draw", "Potion", "Doom", "Strength", "Dexterity", "Focus", "Vigor", "Thorns",
		"Regen", "Artifact", "Hits"
	};

	/// <summary>Before "Per": what has to happen for each reward (AttacksPerEnergy = attacks for each energy): fewer is better.</summary>
	private static readonly string[] RequirementNouns = { "Attacks", "Plays", "Turns", "EnemyMaxHp", "CardsPlayed" };

	/// <summary>
	/// +1 / -1 from a plain value's name, 0 if the name doesn't say: requirements (…Needed, …Threshold, …Interval,
	/// …Lost, a …Cost other than CostReduction) -1; Reduction alone and other Min… names can't be told (MinCost is a
	/// threshold, MinimumDoom a floor); "A per B" goes by A; else a reward word (…Percent, …Multiplier, …Count, Heal…,
	/// Cards…) +1.
	/// </summary>
	public static int NameSign(string name)
	{
		bool Has(string w) => name.IndexOf(w, StringComparison.Ordinal) >= 0;
		if (Has("Hp") && Has("Threshold"))
		{
			return 0;
		}
		if (WorseWords.Any(Has))
		{
			return -1;
		}
		if (name == "CostReduction" || Has("Discount"))
		{
			return 1;
		}
		// Whose reduction; a visual size; an HP threshold (heal below X% wants it high, unlike a counter's threshold).
		if (Has("Reduction") || Has("Scale") || (Has("Hp") && Has("Threshold")))
		{
			return 0;
		}
		if (Has("Cost"))
		{
			return -1;
		}
		if (name.StartsWith("Min", StringComparison.Ordinal))
		{
			return 0;
		}
		int per = name.IndexOf("Per", StringComparison.Ordinal);
		if (per > 0 && per + 3 < name.Length && char.IsUpper(name[per + 3]))
		{
			string before = name.Substring(0, per);
			if (RequirementNouns.Contains(before))
			{
				return -1;
			}
			return BetterWords.Any(w => before.IndexOf(w, StringComparison.Ordinal) >= 0) ? 1 : 0;
		}
		return BetterWords.Any(Has) ? 1 : 0;
	}

	// ------------------------------------------------------------------ trigger tiers

	/// <summary>
	/// How often a hook pays out, as a cost category (balance.jsonc): A constant (several times a turn), B per turn,
	/// C occasional (a few times a combat), D once a combat, E outside combat (rooms, rewards, shop, rest).
	/// Every hook the game's powers and relics override is listed (151 in v0.113.1).
	/// </summary>
	public static readonly IReadOnlyDictionary<string, string> TierFamilies = new Dictionary<string, string>
	{
		["A"] = "triggerConstant", ["B"] = "triggerTurn", ["C"] = "triggerOccasional", ["D"] = "triggerCombat", ["E"] = "triggerRun"
	};

	private static readonly Dictionary<string, string> HookTiers = BuildHookTiers();

	private static Dictionary<string, string> BuildHookTiers()
	{
		Dictionary<string, string> tiers = new Dictionary<string, string>(StringComparer.Ordinal);
		void Add(string tier, string hooks)
		{
			foreach (string h in hooks.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				tiers[h] = tier;
			}
		}
		// A: per card played, per hit or attack dealt, per Block gained, per card drawn / created / moved.
		Add("A", "AfterCardPlayed BeforeCardPlayed ModifyCardPlayCount AfterModifyingCardPlayCount ShouldPlay ModifyCardPlayResultLocation AfterModifyingCardPlayResultLocation TryModifyEnergyCostInCombat TryModifyEnergyCostInCombatLate TryModifyStarCost TryModifyKeywordsInCombat ModifyXValue");
		Add("A", "ModifyDamageMultiplicative ModifyDamageAdditive AfterDamageGiven AfterAttack BeforeAttack ModifyAttackHitCount AfterModifyingDamageAmount ModifyDamageCap");
		Add("A", "ModifyBlockAdditive ModifyBlockMultiplicative AfterModifyingBlockAmount AfterBlockGained");
		Add("A", "AfterCardDrawn AfterCardDrawnEarly ShouldDraw AfterPreventingDraw AfterCardGeneratedForCombat AfterCardEnteredCombat AfterCardChangedPiles AfterShuffle AfterHandEmptied");
		// B: per turn; per damage taken; per power applied; per energy / star / Forge; per orb; per arrow.
		Add("B", "AfterAutoPrePlayPhaseEntered AfterAutoPrePlayPhaseEnteredLate AfterAutoPostPlayPhaseEntered");
		Add("B", "AfterSideTurnStart AfterSideTurnStartLate BeforeSideTurnStart AfterPlayerTurnStart AfterPlayerTurnStartLate AfterSideTurnEnd AfterSideTurnEndLate BeforeSideTurnEnd BeforeSideTurnEndEarly BeforeSideTurnEndVeryEarly BeforeHandDraw ModifyHandDraw AfterModifyingHandDraw ModifyMaxEnergy AfterEnergyReset AfterEnergyResetLate ShouldPlayerResetEnergy ShouldClearBlock AfterBlockCleared AfterPreventingBlockClear ShouldFlush AfterFlush ShouldTakeExtraTurn ShouldTakeExtraTurnEarly AfterTakingExtraTurn");
		Add("B", "AfterDamageReceived BeforeDamageReceived ModifyHpLostAfterOsty ModifyHpLostAfterOstyLate AfterModifyingHpLostAfterOsty ModifyHpLostBeforeOstyLate AfterModifyingHpLostBeforeOsty AfterBlockBroken AfterCurrentHpChanged ModifyUnblockedDamageTarget ModifyPreBlockDamageTarget");
		Add("B", "BeforeApplied AfterPowerAmountChanged BeforePowerAmountChanged TryModifyPowerAmountReceived AfterModifyingPowerAmountReceived ModifyPowerAmountGivenAdditive ModifyPowerAmountGivenMultiplicative AfterModifyingPowerAmountGiven");
		Add("B", "AfterEnergySpent ModifyEnergyGain AfterModifyingEnergyGain AfterStarsSpent AfterStarsGained AfterForge");
		Add("B", "AfterOrbChanneled AfterOrbEvoked ModifyOrbValue ModifyOrbPassiveTriggerCounts AfterModifyingOrbPassiveTriggerCount AfterArrowShot AfterArrowDislodged AfterArrowImpaled");
		// C: per card exhausted / discarded, per death or survival, per potion.
		Add("C", "AfterCardExhausted AfterCardDiscarded");
		Add("C", "AfterDeath BeforeDeath ShouldDieLate AfterPreventingDeath AfterDiedToDoom ShouldOwnerDeathTriggerFatal ShouldCreatureBeRemovedFromCombatAfterDeath ShouldPowerBeRemovedAfterOwnerDeath ShouldPowerBeRemovedOnDeath ShouldStopCombatFromEnding ShouldAllowHitting AfterCreatureAddedToCombat AfterOstyRevived");
		Add("C", "AfterPotionUsed BeforePotionUsed AfterPotionProcured AfterPotionDiscarded ShouldProcurePotion ShouldForcePotionReward");
		// D: once a combat.
		Add("D", "BeforeCombatStart BeforeCombatStartLate AfterCombatEnd AfterCombatVictory AfterCombatVictoryEarly BeforeCombatRewardOffered GetScaledAmountForMultiplayer");
		// E: outside combat.
		Add("E", "AfterRoomEntered ModifyUnknownMapPointRoomTypes ModifyGeneratedMap ModifyGeneratedMapLate ShouldAllowFreeTravel ShouldGenerateTreasure IsAllowedAtNeow");
		Add("E", "TryModifyRewards TryModifyRewardsLate AfterModifyingRewards TryModifyCardRewardOptions TryModifyCardRewardOptionsLate AfterModifyingCardRewardOptions ModifyCardRewardCreationOptions TryModifyCardRewardAlternatives TryModifyCardBeingAddedToDeck");
		Add("E", "ModifyGoldGained AfterModifyingGoldGained AfterGoldGained ModifyMerchantPrice ModifyMerchantCardCreationResults ShouldRefillMerchantEntry AfterItemPurchased");
		Add("E", "TryModifyRestSiteOptions TryModifyRestSiteHealRewards ModifyRestSiteHealAmount AfterRestSiteHeal ModifyExtraRestSiteHealText ShouldDisableRemainingRestSiteOptions");
		return tiers;
	}

	/// <summary>
	/// The trigger tier of a hook, or null if it isn't a hook (OnPlay, a helper method, ...). A mod's wrapper named
	/// after the hook plus "Compat" (Hextech Runes: ModifyDamageMultiplicativeCompat) counts as the hook.
	/// </summary>
	public static string HookTier(string hook)
	{
		if (hook == null)
		{
			return null;
		}
		if (HookTiers.TryGetValue(hook, out string t))
		{
			return t;
		}
		return (hook.EndsWith("Compat", StringComparison.Ordinal) && HookTiers.TryGetValue(hook.Substring(0, hook.Length - 6), out t)) ? t : null;
	}

	/// <summary>Turn-start / turn-end hooks: often bookkeeping (resets, end-of-turn batches) next to the real trigger.</summary>
	private static readonly HashSet<string> TurnPhaseHooks = new HashSet<string>
	{
		"AfterSideTurnStart", "AfterSideTurnStartLate", "BeforeSideTurnStart", "AfterPlayerTurnStart", "AfterPlayerTurnStartLate",
		"AfterSideTurnEnd", "AfterSideTurnEndLate", "BeforeSideTurnEnd", "BeforeSideTurnEndEarly", "BeforeSideTurnEndVeryEarly"
	};

	/// <summary>
	/// The trigger-tier category for a value used in these methods. The most frequent tier wins, but turn-start and
	/// turn-end hooks only count when nothing else triggers (Dark Embrace draws per Exhaust; its turn-end read only
	/// batches Ethereal cards). A per-turn hook that checks the turn number (turn 1 only, every N turns) counts as
	/// once a combat. Null if no method is a hook.
	/// </summary>
	public static string TriggerFamily(IEnumerable<MethodCode> methods)
	{
		List<(string Tier, bool TurnPhase)> found = new List<(string, bool)>();
		foreach (MethodCode m in methods)
		{
			string tier = HookTier(m.Owner);
			if (tier == "B" && ChecksTurn(m))
			{
				tier = "D";
			}
			if (tier != null)
			{
				found.Add((tier, TurnPhaseHooks.Contains(m.Owner)));
			}
		}
		List<string> tiers = (found.Any(f => !f.TurnPhase) ? found.Where(f => !f.TurnPhase) : found).Select(f => f.Tier).ToList();
		return (tiers.Count == 0) ? null : TierFamilies[tiers.Min(StringComparer.Ordinal)];
	}

	/// <summary>A relic value's trigger tier: the hooks it is read in (not OnUpgrade, not property getters).</summary>
	public static string TriggerFamily(ItemCode item, string var)
	{
		HashSet<string> names = new HashSet<string>(item.Vars.Select(x => x.Name));
		return TriggerFamily(Reads(item, names).Where(r => r.Var == var && r.Method.Name != "OnUpgrade" && !r.Method.Name.StartsWith("get_", StringComparison.Ordinal)).Select(r => r.Method));
	}

	/// <summary>A power's trigger tier: the hooks where it reads its own Amount (what a bigger amount pays out).</summary>
	public static string PowerTriggerFamily(ItemCode power)
	{
		return TriggerFamily(power.Methods.Where(m => !m.Name.StartsWith("get_", StringComparison.Ordinal) && m.Body.Any(x => x.IsCall && (x.Method == "get_Amount" || x.Method == "get_AmountOnTurnStart"))));
	}

	// ------------------------------------------------------------------ cost category

	/// <summary>Turn hooks: a value read here pays out every turn (unless the hook checks for turn 1).</summary>
	private static readonly HashSet<string> TurnHooks = new HashSet<string> { "AfterSideTurnStart", "BeforeSideTurnStart", "AfterPlayerTurnStart", "BeforeHandDraw" };

	/// <summary>
	/// The cost category the value's use implies, or null to fall back to the name-based default. How often a bonus
	/// pays out is what the pricier categories are for:
	/// <list type="bullet">
	/// <item>energy read in ModifyMaxEnergy: energy every turn → persistentEnergy;</item>
	/// <item>a draw bonus read in ModifyHandDraw: draw every turn → persistentDraw;</item>
	/// <item>cards read in a turn hook: cards each turn → generation, or selection if the hook asks you to choose;</item>
	/// <item>(a hook that checks the turn number or counts turns pays out only on some turns, so it doesn't count);</item>
	/// <item>max HP gained outside pickup (after combats, when gold comes in, ...) → permanentGrowth.</item>
	/// </list>
	/// </summary>
	public static string Category(ItemCode item, VarInfo v, Verdict verdict)
	{
		if (verdict.Sign <= 0)
		{
			return null;
		}
		HashSet<string> names = new HashSet<string>(item.Vars.Select(x => x.Name));
		List<Read> uses = Reads(item, names).Where(r => r.Var == v.Name && r.Method.Name != "OnUpgrade" && !r.Method.Name.StartsWith("get_", StringComparison.Ordinal)).ToList();
		if (uses.Count == 0)
		{
			return null;
		}
		// "Every turn" only when the hook doesn't check which turn it is (first turn only, every N turns, ...).
		HashSet<string> hooks = new HashSet<string>(uses.Where(r => !ChecksTurn(r.Method)).Select(r => r.Method.Owner));
		bool energy = v.Name == "Energy" || v.Class == "EnergyVar" || v.Name.EndsWith("Energy", StringComparison.Ordinal);
		bool cards = v.Name == "Cards" || v.Class == "CardsVar";
		if (energy && hooks.Contains("ModifyMaxEnergy"))
		{
			return "persistentEnergy";
		}
		if (cards && hooks.Contains("ModifyHandDraw"))
		{
			return "persistentDraw";
		}
		if (cards && hooks.Overlaps(TurnHooks))
		{
			bool choose = uses.Where(r => TurnHooks.Contains(r.Method.Owner) && !ChecksTurn(r.Method)).Any(r => r.Method.Body.Any(x => x.IsCall && x.Method != null
				&& (x.Type == "CardSelectCmd" || x.Method.IndexOf("Choose", StringComparison.Ordinal) >= 0)));
			return choose ? "selection" : "generation";
		}
		if ((v.Name == "MaxHp" || v.Class == "MaxHpVar") && uses.Any(r => r.Method.Owner != "AfterObtained" && r.Method.Body.Any(x => x.IsCall && x.Method == "GainMaxHp")))
		{
			return "permanentGrowth";
		}
		return null;
	}

	/// <summary>The method looks at the turn number or a turns-seen counter: its effect is limited to some turns.</summary>
	private static bool ChecksTurn(MethodCode m)
	{
		return m.Body.Any(x => (x.IsCall && x.Method != null && (x.Method == "get_TurnNumber" || x.Method == "get_RoundNumber" || x.Method.IndexOf("TurnsSeen", StringComparison.Ordinal) >= 0))
			|| (x.Str != null && x.Str.IndexOf("TurnsSeen", StringComparison.Ordinal) >= 0));
	}

	// ------------------------------------------------------------------ reading values

	/// <summary>Where the code reaches a value: DynamicVars["X"] or a typed accessor like DynamicVars.Damage.</summary>
	public sealed class Read
	{
		public MethodCode Method;

		public string Var;

		/// <summary>First instruction of the accessor (the ldstr, or the typed getter).</summary>
		public int Start;

		/// <summary>Last instruction: the .BaseValue / .IntValue getter if there is one, else the accessor.</summary>
		public int End;
	}

	public static IEnumerable<Read> Reads(ItemCode item, ISet<string> names)
	{
		foreach (MethodCode m in item.Methods)
		{
			List<Instr> b = m.Body;
			for (int i = 0; i < b.Count; i++)
			{
				string name = null;
				int start = i;
				if (b[i].IsCall && b[i].Type == VarSet && b[i].Method == "get_Item" && i > 0 && b[i - 1].Op == "ldstr")
				{
					name = b[i - 1].Str;
					start = i - 1;
				}
				else if (b[i].IsCall && b[i].Type == VarSet && b[i].Method.StartsWith("get_", StringComparison.Ordinal) && b[i].Method != "get_Item" && b[i].Method != "get_Keys" && b[i].Method != "get_Values" && b[i].Method != "get_Count")
				{
					name = Resolve(b[i].Method.Substring(4), names);
				}
				if (name == null)
				{
					continue;
				}
				int end = i;
				if (i + 1 < b.Count && b[i + 1].IsCall && (b[i + 1].Method == "get_BaseValue" || b[i + 1].Method == "get_IntValue"))
				{
					end = i + 1;
				}
				yield return new Read { Method = m, Var = name, Start = start, End = end };
			}
		}
	}

	/// <summary>An accessor or UpgradeValueBy target name to the value's name: as is, or with "Power" / "Var" added.</summary>
	private static string Resolve(string name, ISet<string> names)
	{
		if (names.Contains(name))
		{
			return name;
		}
		foreach (string candidate in new[] { name + "Power", name + "Var" })
		{
			if (names.Contains(candidate))
			{
				return candidate;
			}
		}
		return name;
	}

	// ------------------------------------------------------------------ rule: the game's own upgrade

	private static int UpgradeSign(ItemCode item, ISet<string> names, string var)
	{
		foreach (MethodCode m in item.Methods.Where(x => x.Name == "OnUpgrade"))
		{
			List<Instr> b = m.Body;
			List<Read> reads = Reads(new ItemCode { Methods = new List<MethodCode> { m } }, names).ToList();
			for (int i = 0; i < b.Count; i++)
			{
				if (!(b[i].IsCall && b[i].Method == "UpgradeValueBy"))
				{
					continue;
				}
				Read r = reads.LastOrDefault(x => x.End < i);
				if (r == null || r.Var != var)
				{
					continue;
				}
				int sign = DecimalSign(b, r.End + 1, i);
				if (sign != 0)
				{
					return sign;
				}
			}
		}
		return 0;
	}

	/// <summary>The sign of a decimal constant built between from (inclusive) and to (exclusive).</summary>
	private static int DecimalSign(List<Instr> b, int from, int to)
	{
		List<double> numbers = new List<double>();
		for (int i = from; i < to; i++)
		{
			Instr x = b[i];
			if (x.Op == "ldsfld" && x.Type == "Decimal")
			{
				return x.Str == "One" ? 1 : (x.Str == "MinusOne" ? -1 : 0);
			}
			if (x.Num.HasValue)
			{
				numbers.Add(x.Num.Value);
			}
			if (x.Op == "newobj" && x.Type == "Decimal")
			{
				if (x.ParamTypes.Length == 5 && numbers.Count >= 5)
				{
					// decimal(lo, mid, hi, isNegative, scale)
					List<double> n = numbers.Skip(numbers.Count - 5).ToList();
					bool zero = n[0] == 0 && n[1] == 0 && n[2] == 0;
					return zero ? 0 : (n[3] != 0 ? -1 : 1);
				}
				return numbers.Count > 0 ? Math.Sign(numbers[numbers.Count - 1]) : 0;
			}
			if (x.IsCall && x.Type == "Decimal" && x.Method == "op_Implicit" && numbers.Count > 0)
			{
				return Math.Sign(numbers[numbers.Count - 1]);
			}
		}
		return numbers.Count > 0 ? Math.Sign(numbers[numbers.Count - 1]) : 0;
	}

	// ------------------------------------------------------------------ rules: how the value is used

	private static bool IsConversion(Instr x)
	{
		return x.Op.StartsWith("conv.", StringComparison.Ordinal)
			|| (x.IsCall && (x.Type == "Decimal" || x.Type == "Convert") && (x.Method == "op_Explicit" || x.Method == "op_Implicit" || x.Method == "ToInt32" || x.Method == "ToDecimal"));
	}

	/// <summary>True if, right after the value is read (skipping casts), the next operation matches: the value is its right-hand operand.</summary>
	private static bool NextOp(Read r, Func<Instr, bool> test)
	{
		List<Instr> b = r.Method.Body;
		int i = r.End + 1;
		while (i < b.Count && IsConversion(b[i]))
		{
			i++;
		}
		return i < b.Count && test(b[i]);
	}

	private static bool IsDivide(Instr x)
	{
		return x.Op == "rem" || x.Op == "rem.un" || x.Op == "div" || x.Op == "div.un"
			|| (x.IsCall && x.Type == "Decimal" && (x.Method == "op_Division" || x.Method == "op_Modulus" || x.Method == "Divide" || x.Method == "Remainder"));
	}

	private static bool IsSubtract(Instr x)
	{
		return x.Op == "sub" || x.Op == "sub.ovf" || x.Op == "sub.ovf.un"
			|| (x.IsCall && x.Type == "Decimal" && (x.Method == "op_Subtraction" || x.Method == "Subtract"));
	}

	private static readonly HashSet<string> CompareOps = new HashSet<string>
	{
		"clt", "cgt", "ceq", "clt.un", "cgt.un", "bge", "bgt", "ble", "blt", "beq", "bne.un", "bge.un", "bgt.un", "ble.un", "blt.un",
		"bge.s", "bgt.s", "ble.s", "blt.s", "beq.s", "bne.un.s", "bge.un.s", "bgt.un.s", "ble.un.s", "blt.un.s"
	};

	private static readonly HashSet<string> CompareMethods = new HashSet<string>
	{
		"op_GreaterThan", "op_GreaterThanOrEqual", "op_LessThan", "op_LessThanOrEqual", "op_Equality", "op_Inequality", "Compare"
	};

	/// <summary>Compared against something, except as a loop's bound (a backward branch: for (i = 0; i &lt; N; i++)).</summary>
	private static bool IsCompared(Read r)
	{
		List<Instr> b = r.Method.Body;
		int i = r.End + 1;
		while (i < b.Count && IsConversion(b[i]))
		{
			i++;
		}
		if (i >= b.Count)
		{
			return false;
		}
		Instr x = b[i];
		if (CompareOps.Contains(x.Op))
		{
			return !(x.Target.HasValue && x.Target.Value <= i);
		}
		if (x.IsCall && x.Type == "Decimal" && CompareMethods.Contains(x.Method))
		{
			// The decimal comparison's result feeds a branch: a backward one is a loop bound.
			int j = i + 1;
			return !(j < b.Count && b[j].Target.HasValue && b[j].Target.Value <= j);
		}
		return false;
	}

	/// <summary>Gold, energy, ... taken from the owner (PlayerCmd.Lose*), or the amount of damage dealt to the owner.</summary>
	private static bool HurtsOwner(Read r)
	{
		List<Instr> b = r.Method.Body;
		for (int i = r.End + 1; i < b.Count && i <= r.End + 25; i++)
		{
			Instr x = b[i];
			if (!x.IsCall)
			{
				continue;
			}
			if (x.Type == "PlayerCmd" && x.Method.StartsWith("Lose", StringComparison.Ordinal))
			{
				return ArgContains(b, i, r);
			}
			if (x.Type == "CreatureCmd" && x.Method == "Damage" && x.ParamTypes.Length >= 3)
			{
				int amountArg = ArgIndex(x, 2);
				(int s, int e) target = ArgSpan(b, i, amountArg - 1);
				(int s, int e) amount = ArgSpan(b, i, amountArg);
				// The target must be the owner itself (ends in Owner.Creature), not e.g. Owner.Creature.CombatState.HittableEnemies.
				return amount.s <= r.Start && r.End <= amount.e && target.s >= 0 && b[target.e].IsCall && b[target.e].Method == "get_Creature" && IsOwnerCreature(b, target.s, target.e);
			}
		}
		return false;
	}

	/// <summary>CreatureCmd.Damage(choiceContext, target, amount, ...): the amount's position, allowing for no context.</summary>
	private static int ArgIndex(Instr call, int withContext)
	{
		return (call.ParamTypes.Length > 0 && call.ParamTypes[0].Contains("Context")) ? withContext : withContext - 1;
	}

	private static bool ArgContains(List<Instr> b, int call, Read r)
	{
		for (int a = 0; a < b[call].ParamTypes.Length; a++)
		{
			(int s, int e) span = ArgSpan(b, call, a);
			if (span.s >= 0 && span.s <= r.Start && r.End <= span.e)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// The instructions that push argument <paramref name="arg"/> of the call at <paramref name="call"/>, by walking back
	/// over the stack effects. (-1, -1) if it can't be told (e.g. a branch in the middle).
	/// </summary>
	public static (int Start, int End) ArgSpan(List<Instr> b, int call, int arg)
	{
		bool instance = b[call].Op == "callvirt" || (b[call].Op == "call" && b[call].Pops > b[call].ParamTypes.Length);
		int count = b[call].ParamTypes.Length + (instance ? 1 : 0);
		int index = arg + (instance ? 1 : 0);
		if (index < 0 || index >= count)
		{
			return (-1, -1);
		}
		// Walking back from the call, "produced" counts the values the instructions from i to call-1 leave on the
		// stack. Argument k starts where produced first reaches count - k (the last argument is on top).
		int[] starts = Enumerable.Repeat(-1, count).ToArray();
		int produced = 0;
		int need = 1;
		for (int i = call - 1; i >= 0 && need <= count; i--)
		{
			Instr x = b[i];
			// Short forward branches inside an argument (x?.Y, a ? b : c) still add up on a straight walk; a return,
			// throw or backward jump means we left the argument.
			if (x.Op == "ret" || x.Op == "throw" || (x.Target.HasValue && x.Target.Value <= i))
			{
				return (-1, -1);
			}
			produced += x.Pushes - x.Pops;
			while (need <= count && produced >= need)
			{
				starts[count - need] = i;
				need++;
			}
		}
		if (starts[index] < 0)
		{
			return (-1, -1);
		}
		int end = (index + 1 < count) ? starts[index + 1] - 1 : call - 1;
		return (end < starts[index]) ? (-1, -1) : (starts[index], end);
	}

	private static bool IsOwnerCreature(List<Instr> b, int s, int e)
	{
		bool owner = false;
		for (int i = s; i <= e; i++)
		{
			if (b[i].IsCall && b[i].Method == "get_Owner")
			{
				owner = true;
			}
			if (owner && b[i].IsCall && b[i].Method == "get_Creature")
			{
				return true;
			}
		}
		return false;
	}

	// ------------------------------------------------------------------ rule: powers

	/// <summary>
	/// "self", "enemy", or null when the calls that apply the power disagree or can't be read. Those calls are the
	/// game's PowerCmd.Apply&lt;P&gt;, a mod's wrapper of it (a *PowerCmd* class's Apply&lt;P&gt;, e.g. Hextech Runes'
	/// HextechPowerCmdCompat), or a generic helper of the item's own (from a base class) called with &lt;P&gt;, whose
	/// body applies its type parameter (Hextech's forges: ApplyStackedPowerAtCombatStart&lt;P&gt;).
	/// </summary>
	public static string PowerTarget(ItemCode item, string power)
	{
		HashSet<string> targets = new HashSet<string>();
		HashSet<string> helpers = new HashSet<string>(item.Methods.Select(m => m.Name));
		foreach (MethodCode m in item.Methods)
		{
			List<Instr> b = m.Body;
			for (int i = 0; i < b.Count; i++)
			{
				Instr x = b[i];
				if (!x.IsCall || x.GenericArgs.Length != 1 || x.GenericArgs[0] != power)
				{
					continue;
				}
				if (IsApplyPower(x))
				{
					targets.Add(ApplyTarget(b, i));
				}
				else if (x.Method != null && helpers.Contains(x.Method))
				{
					// The helper's own Apply calls (it and its async body), whatever they name the type parameter.
					foreach (MethodCode h in item.Methods.Where(h => h.Name == x.Method || h.Owner == x.Method))
					{
						for (int j = 0; j < h.Body.Count; j++)
						{
							if (h.Body[j].IsCall && h.Body[j].GenericArgs.Length == 1 && IsApplyPower(h.Body[j]))
							{
								targets.Add(ApplyTarget(h.Body, j));
							}
						}
					}
				}
			}
		}
		if (targets.Count == 1 && !targets.Contains("?"))
		{
			return targets.First();
		}
		return null;
	}

	/// <summary>
	/// The power a read value is the amount of (the next power Apply call takes it as its amount, the argument after
	/// the target) and its target, or (null, null).
	/// </summary>
	private static (string Power, string Target) AppliedPower(Read r)
	{
		List<Instr> b = r.Method.Body;
		for (int i = r.End + 1; i < b.Count && i <= r.End + 30; i++)
		{
			Instr x = b[i];
			if (!x.IsCall || x.GenericArgs.Length != 1 || !IsApplyPower(x))
			{
				continue;
			}
			int target = Array.FindIndex(x.ParamTypes, p => p == "Creature" || p == "IEnumerable");
			(int s, int e) amount = (target < 0 || target + 1 >= x.ParamTypes.Length) ? (-1, -1) : ArgSpan(b, i, target + 1);
			if (amount.s >= 0 && amount.s <= r.Start && r.End <= amount.e)
			{
				return (x.GenericArgs[0], ApplyTarget(b, i));
			}
			return (null, null);
		}
		return (null, null);
	}

	/// <summary>PowerCmd.Apply&lt;P&gt;, or a mod's PowerCmd wrapper of it.</summary>
	private static bool IsApplyPower(Instr x)
	{
		return x.Method == "Apply" && x.Type != null && x.Type.IndexOf("PowerCmd", StringComparison.Ordinal) >= 0 && x.ParamTypes.Length >= 2;
	}

	/// <summary>Who an Apply call at <paramref name="i"/> targets: its first Creature (or list of creatures) argument.</summary>
	private static string ApplyTarget(List<Instr> b, int i)
	{
		Instr x = b[i];
		int arg = Array.FindIndex(x.ParamTypes, p => p == "Creature" || p == "IEnumerable");
		if (arg < 0)
		{
			return "?";
		}
		(int s, int e) span = ArgSpan(b, i, arg);
		string target = span.s < 0 ? "?" : Classify(b, span.s, span.e);
		// A creature the method only gets past when it is on the enemy side (if (target.Side == CombatSide.Enemy)).
		if (target == "?" && span.s >= 0 && CheckedEnemy(b, span.s, span.e, i))
		{
			target = "enemy";
		}
		// An unnamed loop variable (foreach (Creature item in ...HittableEnemies)): an enemy if the method walks an enemy list.
		if (target == "?" && span.s >= 0 && span.s == span.e && b[span.s].Op.StartsWith("ldloc", StringComparison.Ordinal)
			&& b.Any(y => y.IsCall && y.Method != null && y.Method.IndexOf("nem", StringComparison.Ordinal) >= 0))
		{
			target = "enemy";
		}
		return target;
	}

	/// <summary>CombatSide.Enemy (CombatSide: None 0, Player 1, Enemy 2).</summary>
	private const int EnemySide = 2;

	/// <summary>
	/// True if the creature pushed by b[s..e] has its Side compared with the enemy side earlier in the method, and the
	/// Apply call at <paramref name="apply"/> can only be reached when it is equal: the "not equal" branch jumps past
	/// the call or straight out of the method (if (x.Side == Enemy) { Apply(x) }, or if (x.Side != Enemy) return).
	/// </summary>
	private static bool CheckedEnemy(List<Instr> b, int s, int e, int apply)
	{
		int length = e - s + 1;
		for (int c = 0; c + length + 2 < apply; c++)
		{
			if (!SameCode(b, c, s, length))
			{
				continue;
			}
			int side = c + length;
			Instr call = b[side];
			Instr value = b[side + 1];
			Instr branch = b[side + 2];
			if (!call.IsCall || call.Method != "get_Side" || value.Num != EnemySide || !branch.Target.HasValue)
			{
				continue;
			}
			int to = branch.Target.Value;
			if (branch.Op.StartsWith("bne", StringComparison.Ordinal) && (to > apply || Exits(b[to])))
			{
				return true;
			}
			if (branch.Op.StartsWith("beq", StringComparison.Ordinal) && to <= apply && side + 3 < b.Count && Exits(b[side + 3]))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>Hooks that change a hit's damage: what they return is the factor (multiplicative) or the bonus (additive).</summary>
	private static readonly HashSet<string> DamageHooks = new HashSet<string> { "ModifyDamageMultiplicative", "ModifyDamageAdditive" };

	/// <summary>The damage hooks' dealer parameter, as the game's hook API names it.</summary>
	private const string DealerParameter = "dealer";

	/// <summary>
	/// True if the read is what a damage hook (or a mod's …Compat wrapper of one) returns, on a path the hook only
	/// reaches when the hit's dealer is an enemy: one of the checks leading there is dealer.Side == Enemy, or a call
	/// to a helper of the item's own, given the dealer, that returns false unless that creature is an enemy
	/// (if (!IsEnemyDamageToOwner(target, dealer)) return 1m; return DynamicVars["DamageTakenMultiplier"]...).
	/// </summary>
	private static bool IsDamageTaken(ItemCode item, Read r)
	{
		string hook = r.Method.Owner ?? r.Method.Name;
		if (hook.EndsWith("Compat", StringComparison.Ordinal))
		{
			hook = hook.Substring(0, hook.Length - 6);
		}
		if (!DamageHooks.Contains(hook))
		{
			return false;
		}
		List<Instr> b = r.Method.Body;
		int next = r.End + 1;
		while (next < b.Count && IsConversion(b[next]))
		{
			next++;
		}
		if (next >= b.Count || b[next].Op != "ret")
		{
			return false;
		}
		// Walk back over the conditional branches that lead to the read (each one's other way leaves or skips it).
		for (int j = r.Start - 1; j >= 0; j--)
		{
			Instr br = b[j];
			if (!br.Target.HasValue || br.Op == "br" || br.Op == "br.s" || br.Op.StartsWith("leave", StringComparison.Ordinal))
			{
				continue;
			}
			int to = br.Target.Value;
			bool takenReaches = to <= r.Start && to > j && !b.Skip(to).Take(r.Start - to).Any(Exits);
			bool fallReaches = to > r.End && !b.Skip(j + 1).Take(r.Start - j - 1).Any(Exits);
			if (!takenReaches && !fallReaches)
			{
				return false;
			}
			// Inline: dealer.Side == Enemy, with the "not equal" way skipping the read.
			if (j >= 3 && b[j - 1].Num == EnemySide && b[j - 2].IsCall && b[j - 2].Method == "get_Side" && IsLoadOf(b[j - 3], DealerParameter)
				&& ((br.Op.StartsWith("bne", StringComparison.Ordinal) && fallReaches) || (br.Op.StartsWith("beq", StringComparison.Ordinal) && takenReaches)))
			{
				return true;
			}
			// A helper's answer: the read is reached when it returns true, and it returns false unless the dealer is an enemy.
			bool onTrue = br.Op.StartsWith("brtrue", StringComparison.Ordinal) || br.Op == "brinst" || br.Op == "brinst.s";
			bool onFalse = br.Op.StartsWith("brfalse", StringComparison.Ordinal) || br.Op.StartsWith("brnull", StringComparison.Ordinal) || br.Op.StartsWith("brzero", StringComparison.Ordinal);
			if (j >= 1 && b[j - 1].IsCall && ((onTrue && takenReaches) || (onFalse && fallReaches)) && HelperNeedsEnemyDealer(item, b, j - 1))
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsLoadOf(Instr x, string parameter)
	{
		return x.Op.StartsWith("ldarg", StringComparison.Ordinal) && x.Str == parameter;
	}

	/// <summary>
	/// The call at <paramref name="call"/> is to a helper of the item's own that is given the hook's dealer, and its body
	/// returns false unless that argument is an enemy (dealer.Side != Enemy jumps to the "false" end).
	/// </summary>
	private static bool HelperNeedsEnemyDealer(ItemCode item, List<Instr> b, int call)
	{
		Instr x = b[call];
		MethodCode helper = item.Methods.FirstOrDefault(m => m.Name == x.Method && m.Owner == x.Method);
		if (helper == null)
		{
			return false;
		}
		bool instance = x.Op == "callvirt" || (x.Op == "call" && x.Pops > x.ParamTypes.Length);
		for (int k = 0; k < x.ParamTypes.Length; k++)
		{
			(int s, int e) span = ArgSpan(b, call, k);
			if (span.s < 0 || span.s != span.e || !IsLoadOf(b[span.s], DealerParameter))
			{
				continue;
			}
			string argOp = "ldarg." + (k + (instance ? 1 : 0));
			List<Instr> h = helper.Body;
			for (int i = 0; i + 3 < h.Count; i++)
			{
				bool dealerArg = h[i].Op == argOp || (h[i].Op.StartsWith("ldarg", StringComparison.Ordinal) && h[i].Str == DealerParameter);
				if (dealerArg && h[i + 1].IsCall && h[i + 1].Method == "get_Side" && h[i + 2].Num == EnemySide
					&& h[i + 3].Op.StartsWith("bne", StringComparison.Ordinal) && h[i + 3].Target.HasValue && ReturnsFalse(h, h[i + 3].Target.Value))
				{
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>The code at <paramref name="at"/> returns false: ldc.i4.0; ret.</summary>
	private static bool ReturnsFalse(List<Instr> b, int at)
	{
		return at + 1 < b.Count && b[at].Num == 0 && b[at].Op.StartsWith("ldc.i4", StringComparison.Ordinal) && b[at + 1].Op == "ret";
	}

	/// <summary>The instructions at <paramref name="a"/> and <paramref name="c"/> load the same thing, over <paramref name="length"/>.</summary>
	private static bool SameCode(List<Instr> b, int a, int c, int length)
	{
		if (a == c)
		{
			return false;
		}
		for (int k = 0; k < length; k++)
		{
			Instr x = b[a + k];
			Instr y = b[c + k];
			if (x.IsCall || y.IsCall || x.Op != y.Op || x.Str != y.Str || x.Num != y.Num)
			{
				return false;
			}
		}
		return true;
	}

	private static bool Exits(Instr x)
	{
		return x.Op.StartsWith("leave", StringComparison.Ordinal) || x.Op == "ret" || x.Op == "throw";
	}

	private static string Classify(List<Instr> b, int s, int e)
	{
		if (IsOwnerCreature(b, s, e))
		{
			return "self";
		}
		for (int i = s; i <= e; i++)
		{
			if (b[i].Str != null && b[i].Str.IndexOf("player", StringComparison.OrdinalIgnoreCase) >= 0 && i + 1 <= e && b[i + 1].IsCall && b[i + 1].Method == "get_Creature")
			{
				return "self";
			}
		}
		for (int i = s; i <= e; i++)
		{
			Instr x = b[i];
			if (x.IsCall && x.Method == "get_Target")
			{
				return "enemy";
			}
			// A field or local named like an enemy, or a call like CombatState.HittableEnemies / GetEnemies().
			foreach (string n in new[] { x.Str, x.Method })
			{
				if (n != null && (n.IndexOf("Target", StringComparison.Ordinal) >= 0 || n.IndexOf("nem", StringComparison.Ordinal) >= 0 || n.StartsWith("<item>", StringComparison.Ordinal) || n.StartsWith("<e>", StringComparison.Ordinal)))
				{
					return "enemy";
				}
			}
		}
		return "?";
	}
}
