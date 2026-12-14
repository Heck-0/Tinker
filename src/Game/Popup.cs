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
	/// <summary>Full-screen layer: a dimmed backdrop (click to close) and the panel centred on it.</summary>
	private readonly Control _overlay = new Control { Name = "TinkerPopup", Theme = Style(), MouseFilter = Control.MouseFilterEnum.Stop };
	private readonly PanelContainer _root = new PanelContainer();

	private static readonly Color Cream = new Color("F4E8C8"), Gold = new Color("E0A92E"), Ink = new Color("0E1733"), Green = new Color("74DBA0");

	private static StyleBoxFlat Box(Color fill, Color border, int width = 3, int radius = 10, int pad = 14) => new StyleBoxFlat
	{
		BgColor = fill, BorderColor = border, BorderWidthLeft = width, BorderWidthTop = width, BorderWidthRight = width, BorderWidthBottom = width,
		CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
		ContentMarginLeft = pad, ContentMarginRight = pad, ContentMarginTop = pad / 2, ContentMarginBottom = pad / 2
	};

	/// <summary>The game's font at readable sizes, a dark blue panel with a gold border, and buttons to match.</summary>
	private static Theme Style()
	{
		Theme t = new Theme { DefaultFontSize = 30 };
		if (ResourceLoader.Load("res://themes/kreon_bold_shared.tres") is Font font)
		{
			t.DefaultFont = font;
		}
		t.SetStylebox("panel", "PanelContainer", Box(new Color(0.09f, 0.14f, 0.24f, 0.97f), Gold, 4, 16, 40));
		t.SetStylebox("normal", "Button", Box(new Color(0.16f, 0.24f, 0.38f), Gold, 2));
		t.SetStylebox("hover", "Button", Box(new Color(0.24f, 0.34f, 0.52f), Gold, 3));
		t.SetStylebox("pressed", "Button", Box(new Color(0.12f, 0.18f, 0.30f), Gold, 3));
		t.SetStylebox("disabled", "Button", Box(new Color(0.12f, 0.14f, 0.18f, 0.8f), new Color(0.4f, 0.4f, 0.4f), 2));
		t.SetStylebox("focus", "Button", new StyleBoxEmpty());
		foreach (string type in new[] { "Label", "Button" })
		{
			t.SetColor("font_color", type, Cream);
			t.SetColor("font_outline_color", type, Ink);
			t.SetConstant("outline_size", type, 6);
		}
		t.SetColor("font_hover_color", "Button", Gold);
		t.SetColor("font_disabled_color", "Button", new Color(0.55f, 0.55f, 0.55f));
		return t;
	}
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
			button = new Button { Name = "TinkerButton", Text = Text.T("Tinker"), Theme = Style(), CustomMinimumSize = new Vector2(240, 70) };
			button.AddThemeFontSizeOverride("font_size", 34);
			screen.AddChild(button);
			button.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
			button.Position = new Vector2((screen.Size.X - 240) / 2, screen.Size.Y - 95);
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
		ColorRect dim = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Stop };
		dim.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true }) popup._overlay.QueueFree(); };
		CenterContainer center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		screen.AddChild(popup._overlay);
		popup._overlay.AddChild(dim);
		popup._overlay.AddChild(center);
		center.AddChild(popup._root);
		foreach (Control c in new Control[] { popup._overlay, dim, center })
		{
			c.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		}
		popup.Build();
		Action refresh = () => { if (GodotObject.IsInstanceValid(popup._root)) popup.Build(); };
		Shop.Changed += refresh;
		popup._overlay.TreeExiting += () => Shop.Changed -= refresh;
	}

	private void Build()
	{
		foreach (Node child in _root.GetChildren())
		{
			child.QueueFree();
		}
		_root.CustomMinimumSize = new Vector2(900, 0);
		VBoxContainer box = new VBoxContainer();
		box.AddThemeConstantOverride("separation", 16);
		_root.AddChild(box);
		Label title = new Label { Text = ((_item as CardModel)?.Title ?? (_item as RelicModel)?.Title.GetFormattedText() ?? "") + $"   ({Text.T("Gold", _player.Gold)})", HorizontalAlignment = HorizontalAlignment.Center };
		title.AddThemeFontSizeOverride("font_size", 42);
		title.AddThemeColorOverride("font_color", Gold);
		box.AddChild(title);
		box.AddChild(new HSeparator());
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
				b.Pressed += () => { Shop.Request(_player, card, "+" + model.GetType().Name, 1); _overlay.QueueFree(); };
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
		Button back = new Button { Text = Text.T("Back"), CustomMinimumSize = new Vector2(150, 60) };
		back.Pressed += _overlay.QueueFree;
		_buy = new Button { Text = Text.T("Buy"), CustomMinimumSize = new Vector2(150, 60) };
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
		row.AddThemeConstantOverride("separation", 18);
		int cart = _cart.TryGetValue(key, out int c) ? c : 0;
		row.AddChild(new Label { Text = Text.Label(v), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		Label numbers = new Label { Text = $"{TextEdit.Format(Shown(v, have))} → {TextEdit.Format(Shown(v, have + cart))}", CustomMinimumSize = new Vector2(150, 0), HorizontalAlignment = HorizontalAlignment.Center };
		if (cart > 0)
		{
			numbers.AddThemeColorOverride("font_color", Green);
		}
		row.AddChild(numbers);
		Button less = new Button { Text = "−", Disabled = cart == 0, CustomMinimumSize = new Vector2(56, 52) };
		Button more = new Button { Text = "+", CustomMinimumSize = new Vector2(56, 52) };
		less.Pressed += () => { _cart[key] = cart - 1; Build(); };
		more.Pressed += () => { _cart[key] = cart + 1; Build(); };
		row.AddChild(less);
		row.AddChild(new Label { Text = cart.ToString(), CustomMinimumSize = new Vector2(44, 0), HorizontalAlignment = HorizontalAlignment.Center });
		row.AddChild(more);
		row.AddChild(new Label { Text = cart == 0 ? "" : Text.T("Gold", Shop.PriceOf(target, v, cart)), CustomMinimumSize = new Vector2(170, 0), HorizontalAlignment = HorizontalAlignment.Right });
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
		_overlay.QueueFree();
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
