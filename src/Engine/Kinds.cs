using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>
/// A value's price kind (balance.jsonc "kinds"): a downside, else its trigger tier (how often a power or relic hook
/// pays out), else what its use implies (energy or draw every turn...), else its type and name. An exceptions table
/// (balance.jsonc "exceptions") overrides the result for measured outliers.
/// </summary>
public static class Kinds
{
	private static readonly Dictionary<string, string> HookTiers = BuildHookTiers();

	/// <summary>How often a hook pays out: A several times a turn ... E outside combat. Every hook the game's powers and relics use.</summary>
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
		Add("A", "AfterCardPlayed BeforeCardPlayed ModifyCardPlayCount AfterModifyingCardPlayCount ShouldPlay ModifyCardPlayResultLocation AfterModifyingCardPlayResultLocation TryModifyEnergyCostInCombat TryModifyEnergyCostInCombatLate TryModifyStarCost TryModifyKeywordsInCombat ModifyXValue");
		Add("A", "ModifyDamageMultiplicative ModifyDamageAdditive AfterDamageGiven AfterAttack BeforeAttack ModifyAttackHitCount AfterModifyingDamageAmount ModifyDamageCap");
		Add("A", "ModifyBlockAdditive ModifyBlockMultiplicative AfterModifyingBlockAmount AfterBlockGained");
		Add("A", "AfterCardDrawn AfterCardDrawnEarly ShouldDraw AfterPreventingDraw AfterCardGeneratedForCombat AfterCardEnteredCombat AfterCardChangedPiles AfterShuffle AfterHandEmptied");
		Add("B", "AfterAutoPrePlayPhaseEntered AfterAutoPrePlayPhaseEnteredLate AfterAutoPostPlayPhaseEntered");
		Add("B", "AfterSideTurnStart AfterSideTurnStartLate BeforeSideTurnStart AfterPlayerTurnStart AfterPlayerTurnStartLate AfterSideTurnEnd AfterSideTurnEndLate BeforeSideTurnEnd BeforeSideTurnEndEarly BeforeSideTurnEndVeryEarly BeforeHandDraw ModifyHandDraw AfterModifyingHandDraw ModifyMaxEnergy AfterEnergyReset AfterEnergyResetLate ShouldPlayerResetEnergy ShouldClearBlock AfterBlockCleared AfterPreventingBlockClear ShouldFlush AfterFlush ShouldTakeExtraTurn ShouldTakeExtraTurnEarly AfterTakingExtraTurn");
		Add("B", "AfterDamageReceived BeforeDamageReceived ModifyHpLostAfterOsty ModifyHpLostAfterOstyLate AfterModifyingHpLostAfterOsty ModifyHpLostBeforeOstyLate AfterModifyingHpLostBeforeOsty AfterBlockBroken AfterCurrentHpChanged ModifyUnblockedDamageTarget ModifyPreBlockDamageTarget");
		Add("B", "BeforeApplied AfterPowerAmountChanged BeforePowerAmountChanged TryModifyPowerAmountReceived AfterModifyingPowerAmountReceived ModifyPowerAmountGivenAdditive ModifyPowerAmountGivenMultiplicative AfterModifyingPowerAmountGiven");
		Add("B", "AfterEnergySpent ModifyEnergyGain AfterModifyingEnergyGain AfterStarsSpent AfterStarsGained AfterForge");
		Add("B", "AfterOrbChanneled AfterOrbEvoked ModifyOrbValue ModifyOrbPassiveTriggerCounts AfterModifyingOrbPassiveTriggerCount AfterArrowShot AfterArrowDislodged AfterArrowImpaled");
		Add("C", "AfterCardExhausted AfterCardDiscarded AfterDeath BeforeDeath ShouldDieLate AfterPreventingDeath AfterDiedToDoom ShouldOwnerDeathTriggerFatal ShouldCreatureBeRemovedFromCombatAfterDeath ShouldPowerBeRemovedAfterOwnerDeath ShouldPowerBeRemovedOnDeath ShouldStopCombatFromEnding ShouldAllowHitting AfterCreatureAddedToCombat AfterOstyRevived");
		Add("C", "AfterPotionUsed BeforePotionUsed AfterPotionProcured AfterPotionDiscarded ShouldProcurePotion ShouldForcePotionReward");
		Add("D", "BeforeCombatStart BeforeCombatStartLate AfterCombatEnd AfterCombatVictory AfterCombatVictoryEarly BeforeCombatRewardOffered GetScaledAmountForMultiplayer");
		Add("E", "AfterRoomEntered ModifyUnknownMapPointRoomTypes ModifyGeneratedMap ModifyGeneratedMapLate ShouldAllowFreeTravel ShouldGenerateTreasure IsAllowedAtNeow");
		Add("E", "TryModifyRewards TryModifyRewardsLate AfterModifyingRewards TryModifyCardRewardOptions TryModifyCardRewardOptionsLate AfterModifyingCardRewardOptions ModifyCardRewardCreationOptions TryModifyCardRewardAlternatives TryModifyCardBeingAddedToDeck");
		Add("E", "ModifyGoldGained AfterModifyingGoldGained AfterGoldGained ModifyMerchantPrice ModifyMerchantCardCreationResults ShouldRefillMerchantEntry AfterItemPurchased");
		Add("E", "TryModifyRestSiteOptions TryModifyRestSiteHealRewards ModifyRestSiteHealAmount AfterRestSiteHeal ModifyExtraRestSiteHealText ShouldDisableRemainingRestSiteOptions");
		return tiers;
	}

	private static readonly Dictionary<string, string> TierKinds = new Dictionary<string, string>
	{
		["A"] = "triggerConstant", ["B"] = "triggerTurn", ["C"] = "triggerOccasional", ["D"] = "triggerCombat", ["E"] = "triggerRun"
	};

	private static readonly HashSet<string> TurnPhaseHooks = new HashSet<string>
	{
		"AfterSideTurnStart", "AfterSideTurnStartLate", "BeforeSideTurnStart", "AfterPlayerTurnStart", "AfterPlayerTurnStartLate",
		"AfterSideTurnEnd", "AfterSideTurnEndLate", "BeforeSideTurnEnd", "BeforeSideTurnEndEarly", "BeforeSideTurnEndVeryEarly"
	};

	/// <summary>A hook's tier; a mod's "…Compat" wrapper counts as the hook.</summary>
	public static string HookTier(string hook) => hook == null ? null : HookTiers.TryGetValue(hook, out string t) ? t
		: hook.EndsWith("Compat", StringComparison.Ordinal) && HookTiers.TryGetValue(hook.Substring(0, hook.Length - 6), out t) ? t : null;

	/// <summary>
	/// The trigger-tier kind for a value used in these methods: the most frequent tier wins, but turn-phase hooks only
	/// count when nothing else triggers, and a per-turn hook that checks the turn number counts as once a combat.
	/// </summary>
	public static string TriggerKind(IEnumerable<MethodCode> methods)
	{
		List<(string Tier, bool Phase)> found = new List<(string, bool)>();
		foreach (MethodCode m in methods)
		{
			string tier = HookTier(m.Owner);
			if (tier != null)
			{
				found.Add((tier == "B" && ChecksTurn(m) ? "D" : tier, TurnPhaseHooks.Contains(m.Owner)));
			}
		}
		List<string> tiers = (found.Any(f => !f.Phase) ? found.Where(f => !f.Phase) : found).Select(f => f.Tier).ToList();
		return tiers.Count == 0 ? null : TierKinds[tiers.Min(StringComparer.Ordinal)];
	}

	/// <summary>
	/// A power's tier: the hooks where it reads its own Amount. A power that never reads it but counts it down at the
	/// start or end of a turn lasts that many turns: "duration".
	/// </summary>
	public static string PowerKind(ItemCode power) => power == null ? null : TriggerKind(power.Methods.Where(m => !m.Name.StartsWith("get_", StringComparison.Ordinal)
		&& m.Body.Any(x => x.IsCall && x.Method is "get_Amount" or "get_AmountOnTurnStart")))
		?? (power.Methods.Any(m => TurnPhaseHooks.Contains(m.Owner) && m.Body.Any(x => x.IsCall && x.Type == "PowerCmd" && x.Method == "Decrement")) ? "duration" : null);

	private static bool ChecksTurn(MethodCode m) => m.Body.Any(x => (x.IsCall && x.Method != null && (x.Method is "get_TurnNumber" or "get_RoundNumber" || x.Method.Contains("TurnsSeen")))
		|| (x.Str != null && x.Str.Contains("TurnsSeen")));

	private static readonly HashSet<string> TurnHooks = new HashSet<string> { "AfterSideTurnStart", "BeforeSideTurnStart", "AfterPlayerTurnStart", "BeforeHandDraw" };

	/// <summary>The kind a value's use implies (every-turn energy or draw, cards each turn, lasting max HP), or null.</summary>
	private static string UseKind(ItemCode item, VarInfo v, List<Read> uses)
	{
		HashSet<string> hooks = new HashSet<string>(uses.Where(r => !ChecksTurn(r.Method)).Select(r => r.Method.Owner));
		bool energy = v.Class == "EnergyVar" || v.Name.EndsWith("Energy", StringComparison.Ordinal);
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
			return uses.Where(r => TurnHooks.Contains(r.Method.Owner)).Any(r => r.Method.Body.Any(x => x.IsCall && (x.Type == "CardSelectCmd" || (x.Method ?? "").Contains("Choose")))) ? "selection" : "generation";
		}
		return (v.Name == "MaxHp" || v.Class == "MaxHpVar") && uses.Any(r => r.Method.Owner != "AfterObtained" && r.Method.Body.Any(x => x.IsCall && x.Method == "GainMaxHp")) ? "permanentGrowth" : null;
	}

	/// <summary>The default kind from a value's (or power's) name.</summary>
	private static string NameKind(string name, string cls) => (cls, name) switch
	{
		(_, "Damage" or "OstyDamage" or "DamageVar" or "OstyDamageVar" or "damage") => "damage",
		(_, "ExtraDamage" or "CalculationExtra" or "ExtraDamageVar" or "CalculationExtraVar") => "multiplier",
		(_, "Block" or "BlockVar" or "block") => "block",
		(_, "Cards" or "CardsVar" or "draw") => "draw",
		(_, "Energy" or "EnergyVar" or "energy") => "energy",
		(_, "Repeat" or "HitCount" or "Replay" or "RepeatVar" or "HitCountVar" or "repeat" or "hits") => "repeat",
		(_, "StrengthPower" or "DexterityPower" or "FocusPower" or "Loop") => "scaling",
		(_, "Summon" or "MaxHp" or "Stars" or "Forge" or "Gold" or "Heal" or "SummonVar" or "MaxHpVar" or "StarsVar" or "ForgeVar" or "GoldVar" or "HealVar") => "resource",
		(_, "choose" or "selection") => "selection",
		_ when name.EndsWith("Power", StringComparison.Ordinal) => "power",
		_ => "generic"
	};

	/// <summary>Sets every value's Kind.</summary>
	public static void Assign(ItemCode item, List<ValueDef> values, Func<string, ItemCode> powerCode, IReadOnlyDictionary<string, string> exceptions)
	{
		List<Read> reads = Rules.Reads(item).ToList();
		foreach (ValueDef v in values)
		{
			VarInfo info = item.Vars.FirstOrDefault(x => x.Name == v.Key);
			List<Read> uses = reads.Where(r => r.Var == v.Key && r.Method.Name != "OnUpgrade" && !r.Method.Name.StartsWith("get_", StringComparison.Ordinal)).ToList();
			string power = info?.Power ?? (v.Feeds.EndsWith("Power", StringComparison.Ordinal) ? v.Feeds : null);
			// A plain value passed as the amount of a power that lasts N turns (Blur, Equilibrium) is priced as a duration.
			if (power == null && info?.Class == "DynamicVar" && v.Sign > 0
				&& uses.Select(r => Rules.AppliedPower(r).Power).FirstOrDefault(p => p != null) is string applied && PowerKind(powerCode(applied)) == "duration")
			{
				power = applied;
			}
			string kind = v.Sign < 0 ? (v.Kind == "threshold" ? "threshold" : "drawback")
				: v.Kind is "threshold" or "repeat" or "selection" or "multiplier" or "generation" or "cost" ? v.Kind
				: info != null && UseKind(item, info, uses) is string use ? use
				: power != null ? PowerKind(powerCode(power))
				: info != null ? UseKind(item, info, uses) ?? TriggerKind(uses.Select(r => r.Method))
				: v.Sites.Count > 0 ? TriggerKind(item.Methods.Concat(powerCode(v.Sites[0].Code)?.Methods ?? Enumerable.Empty<MethodCode>()).Where(m => v.Sites.Any(s => s.Owner == m.Owner)))
				: null;
			v.Kind = kind ?? NameKind(info?.Name ?? v.Feeds, info?.Class ?? "");
			// Measured exceptions: for this item's value, or for every amount of a power.
			if (exceptions != null && v.Sign > 0 && (exceptions.TryGetValue(item.Name + "." + v.Key, out string forced) || (power != null && exceptions.TryGetValue(power, out forced))))
			{
				v.Kind = forced;
			}
		}
	}
}
