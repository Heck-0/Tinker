using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.InspectScreens;
using Tinker.Engine;
using TextEdit = Tinker.Engine.TextEdit;

namespace Tinker.Game;

/// <summary>
/// The Workshop: a "Tinker" button on the game's card inspect screen (from the deck view) and relic inspect screen,
/// for your own deck cards and relics during a run. It opens a popup: − / + and the price for each value, the
/// enchantments that fit a card, and Buy.
/// </summary>
public sealed class Popup
{
	private readonly PanelContainer _root = new PanelContainer { Name = "TinkerPopup" };
	private AbstractModel _item;
	private Player _player;
	private readonly Dictionary<string, int> _cart = new Dictionary<string, int>();
	private VBoxContainer _rows;
	private Label _total;
	private Button _buy;

	/// <summary>Adds (or updates) the Tinker button on an inspect screen for the item it shows.</summary>
	private static void Attach(Control screen, AbstractModel item)
	{
		Player player = (item as CardModel)?.Owner ?? (item as RelicModel)?.Owner;
		bool mine = player != null && LocalContext.IsMe(player) && (item is CardModel c ? player.Deck.Cards.Contains(c) : player.Relics.Contains(item as RelicModel));
		Button button = screen.GetNodeOrNull<Button>("TinkerButton");
		if (button == null)
		{
			button = new Button { Name = "TinkerButton", Text = Text.T("Tinker"), CustomMinimumSize = new Vector2(180, 56) };
			button.AddThemeFontSizeOverride("font_size", 26);
			screen.AddChild(button);
			button.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
			button.Position = new Vector2(screen.Size.X / 2 - 90, screen.Size.Y - 140);
		}
		button.Visible = mine && (Catalog.ValuesOf(item).Count > 0 || (item is CardModel card && (Shop.EnchantmentsFor(card).Count > 0 || card.Enchantment != null)));
		foreach (var connection in button.GetSignalConnectionList(BaseButton.SignalName.Pressed))
		{
			button.Disconnect(BaseButton.SignalName.Pressed, (Callable)connection["callable"]);
		}
		button.Pressed += () => Open(screen, item, player);
	}

	private static void Open(Control screen, AbstractModel item, Player player)
	{
		screen.GetNodeOrNull("TinkerPopup")?.QueueFree();
		Popup popup = new Popup { _item = item, _player = player };
		screen.AddChild(popup._root);
		popup._root.SetAnchorsPreset(Control.LayoutPreset.Center);
		popup.Build();
		Action refresh = () => { if (GodotObject.IsInstanceValid(popup._root)) popup.Build(); };
		Shop.Changed += refresh;
		popup._root.TreeExiting += () => Shop.Changed -= refresh;
	}

	private void Build()
	{
		foreach (Node child in _root.GetChildren())
		{
			child.QueueFree();
		}
		_root.CustomMinimumSize = new Vector2(620, 0);
		VBoxContainer box = new VBoxContainer();
		box.AddThemeConstantOverride("separation", 10);
		_root.AddChild(box);
		_rows = new VBoxContainer();
		box.AddChild(_rows);
		AbstractModel enchantment = (_item as CardModel)?.Enchantment;
		foreach (AbstractModel target in new[] { _item, enchantment }.Where(t => t != null))
		{
			foreach (ValueDef v in Catalog.ValuesOf(target))
			{
				_rows.AddChild(Row(target, v));
			}
		}
		if (_item is CardModel card)
		{
			HFlowContainer offers = new HFlowContainer();
			foreach ((EnchantmentModel model, ShopEnchantment offer) in Shop.EnchantmentsFor(card))
			{
				Button b = new Button { Text = $"{model.Title.GetFormattedText()} · {offer.Price}", Disabled = _player.Gold < offer.Price, TooltipText = model.DynamicDescription.GetFormattedText() };
				b.Pressed += () => { Shop.Request(_player, card, "+" + model.GetType().Name, 1); _root.QueueFree(); };
				offers.AddChild(b);
			}
			if (offers.GetChildCount() > 0)
			{
				box.AddChild(new Label { Text = Text.T("Enchantments") });
				box.AddChild(offers);
			}
		}
		if (_rows.GetChildCount() == 0 && box.GetChildCount() == 1)
		{
			box.AddChild(new Label { Text = Text.T("NothingToUpgrade") });
		}
		HBoxContainer bottom = new HBoxContainer();
		_total = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		Button back = new Button { Text = Text.T("Back") };
		back.Pressed += _root.QueueFree;
		_buy = new Button { Text = Text.T("Buy") };
		_buy.Pressed += Buy;
		bottom.AddChild(_total);
		bottom.AddChild(back);
		bottom.AddChild(_buy);
		box.AddChild(bottom);
		UpdateTotal();
	}

	/// <summary>One value: label, now → after, − units +, price.</summary>
	private Control Row(AbstractModel target, ValueDef v)
	{
		string key = KeyOf(target, v);
		int have = Store.Of(target).TryGetValue(v.Key, out int h) ? h : 0;
		HBoxContainer row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 12);
		int cart = _cart.TryGetValue(key, out int c) ? c : 0;
		row.AddChild(new Label { Text = Text.Label(v), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		row.AddChild(new Label { Text = $"{TextEdit.Format(Shown(v, have))} → {TextEdit.Format(Shown(v, have + cart))}" });
		Button less = new Button { Text = "−", Disabled = cart == 0 };
		Button more = new Button { Text = "+" };
		less.Pressed += () => { _cart[key] = cart - 1; Build(); };
		more.Pressed += () => { _cart[key] = cart + 1; Build(); };
		row.AddChild(less);
		row.AddChild(new Label { Text = cart.ToString(), CustomMinimumSize = new Vector2(30, 0), HorizontalAlignment = HorizontalAlignment.Center });
		row.AddChild(more);
		row.AddChild(new Label { Text = cart == 0 ? "" : Text.T("Gold", Shop.PriceOf(target, v, cart)), CustomMinimumSize = new Vector2(110, 0), HorizontalAlignment = HorizontalAlignment.Right });
		return row;
	}

	/// <summary>The number the player sees: a paired value in its display units (25%), else the value itself.</summary>
	private static decimal Shown(ValueDef v, int units) => v.PairMode == -100 ? (v.After(units) - 1) * 100 : v.PairMode == 100 ? v.After(units) * 100 : v.After(units);

	private static string KeyOf(AbstractModel target, ValueDef v) => (target is EnchantmentModel ? "e:" : "") + v.Key;

	/// <summary>The cart's total: each value priced after the ones before it (strain), as Buy will charge them.</summary>
	private int Total()
	{
		int total = 0;
		foreach (AbstractModel target in new[] { _item, (_item as CardModel)?.Enchantment }.Where(t => t != null))
		{
			Dictionary<string, int> owned = new Dictionary<string, int>(Store.Of(target));
			foreach (ValueDef v in Catalog.ValuesOf(target).Where(v => _cart.TryGetValue(KeyOf(target, v), out int n) && n > 0))
			{
				int n = _cart[KeyOf(target, v)];
				total += Shop.PriceOf(target, v, n, owned);
				owned[v.Key] = (owned.TryGetValue(v.Key, out int had) ? had : 0) + n;
			}
		}
		return total;
	}

	private void UpdateTotal()
	{
		int total = Total();
		_total.Text = $"{Text.T("Total")}: {Text.T("Gold", total)}" + (total > _player.Gold ? "  " + Text.T("NotEnough") : "");
		_buy.Disabled = total == 0 || total > _player.Gold;
	}

	private void Buy()
	{
		foreach (AbstractModel target in new[] { _item, (_item as CardModel)?.Enchantment }.Where(t => t != null))
		{
			foreach (ValueDef v in Catalog.ValuesOf(target).Where(v => _cart.TryGetValue(KeyOf(target, v), out int n) && n > 0))
			{
				Shop.Request(_player, target, v.Key, _cart[KeyOf(target, v)]);
			}
		}
		_root.QueueFree();
	}

	[HarmonyPatch(typeof(NInspectCardScreen), "SetCard")]
	private static class CardScreenPatch
	{
		private static void Postfix(NInspectCardScreen __instance, List<CardModel> ____cards, int index)
		{
			if (____cards != null && index >= 0 && index < ____cards.Count)
			{
				Attach(__instance, ____cards[index]);
			}
		}
	}

	[HarmonyPatch(typeof(NInspectRelicScreen), "SetRelic")]
	private static class RelicScreenPatch
	{
		private static void Postfix(NInspectRelicScreen __instance, IReadOnlyList<RelicModel> ____relics, int index)
		{
			if (____relics != null && index >= 0 && index < ____relics.Count)
			{
				Attach(__instance, ____relics[index]);
			}
		}
	}
}
