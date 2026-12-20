using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;

namespace Tinker.Game;

/// <summary>
/// What every player sees when someone tinkers: the game's smith sparks on the buyer's character (in combat and at
/// a rest site), and for the other players the card or relic popping out of the buyer's portrait on the left, as
/// the game shows a teammate getting a card. The buyer's own sparks are on the Workshop page (see Workshop).
/// Runs inside the synced purchase, so it plays on every player's game.
/// </summary>
public static class Effects
{
	private static readonly MethodInfo CardPopped = AccessTools.Method(
			typeof(NMultiplayerPlayerState),
			"AnimateCardObtained"
		),
		RelicPopped = AccessTools.Method(typeof(NMultiplayerPlayerState), "AnimateRelicObtained");

	public static void Bought(Player player, AbstractModel item)
	{
		try
		{
			Sparks(player);
			if (!LocalContext.IsMe(player))
			{
				Portrait(player, item);
			}
		}
		catch (Exception ex)
		{
			// Only a picture: never let it stop a purchase.
			Log.Warn("Workshop effect failed: " + ex.Message);
		}
	}

	/// <summary>Silent smith sparks on the buyer's character, where it stands on screen.</summary>
	private static void Sparks(Player player)
	{
		NCreature creature = NCombatRoom.Instance?.GetCreatureNode(player.Creature);
		Node standing =
			creature != null ? creature : NRestSiteRoom.Instance?.Characters.FirstOrDefault(c => c.Player == player);
		NCardSmithVfx sparks = standing == null ? null : NCardSmithVfx.Create(Array.Empty<CardModel>(), playSfx: false);
		if (sparks == null)
		{
			return;
		}
		// As the game does for a teammate who smiths at a rest site; in combat, at the character's middle.
		standing.AddChildSafely(sparks);
		sparks.Position = Vector2.Zero;
		if (creature != null)
		{
			sparks.GlobalPosition = creature.VfxSpawnPosition;
		}
	}

	/// <summary>The bought card (or the card of a bought enchantment) or relic slides out of the buyer's portrait.</summary>
	private static void Portrait(Player player, AbstractModel item)
	{
		NMultiplayerPlayerState portrait = NRun
			.Instance?.GlobalUi.MultiplayerPlayerContainer?.GetChildren()
			.OfType<NMultiplayerPlayerState>()
			.FirstOrDefault(p => p.Player == player);
		if (portrait == null)
		{
			return;
		}
		AbstractModel shown =
			item is EnchantmentModel ? player.Deck.Cards.FirstOrDefault(c => c.Enchantment == item) : item;
		MethodInfo pop =
			shown is RelicModel ? RelicPopped
			: shown is CardModel ? CardPopped
			: null;
		if (pop?.Invoke(portrait, new object[] { shown }) is Task task)
		{
			TaskHelper.RunSafely(task);
		}
	}
}
