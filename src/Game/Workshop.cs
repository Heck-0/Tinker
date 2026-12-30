using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.InspectScreens;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using Tinker.Engine;
using TextEdit = Tinker.Engine.TextEdit;

namespace Tinker.Game;

/// <summary>
/// The Workshop page for one card or relic, opened by the "Tinker" button on the game's inspect screens. Before /
/// After slots, on top which value, in the middle the change, below the size and its price (green if affordable,
/// red if not); the gold and the enchantments for sale on the right.
/// </summary>
public sealed class Workshop
{
	private static readonly Color Ink = new Color("F4E8C8"),
		GoldInk = new Color("F2C24E"),
		Gold = new Color("E0A92E"),
		Dim = new Color(1, 1, 1, 0.25f),
		Affordable = new Color("74DBA0"),
		Unaffordable = new Color("FF8F8F"),
		Rim = new Color("0E1733");
	private static readonly Vector2 Left = new Vector2(375, 458),
		Right = new Vector2(1100, 458),
		Slot = new Vector2(250, 330),
		Middle = new Vector2(735, 455);
	private const string Font = "res://themes/kreon_bold_shared.tres";

	private readonly Player _player;
	private readonly AbstractModel _item;
	private readonly Control _screen,
		_root,
		_canvas;
	private readonly Label _type,
		_change,
		_size,
		_cost,
		_gold;

	/// <summary>The amount's ← / →: dimmed when pressing it would change nothing (← lights up for a value that can be bought the other way).</summary>
	private TextureButton _less,
		_more;
	private readonly VBoxContainer _enchantments;
	private readonly NConfirmButton _confirm;
	private readonly NBackButton _back;
	private readonly Control _before,
		_after;
	private List<(AbstractModel Target, List<ValueDef> Values)> _values;
	private int _index,
		_units = 1;

	private Workshop(Control screen, AbstractModel item, Player player)
	{
		_item = item;
		_player = player;
		_screen = screen;
		_root = new Control { Name = "TinkerWorkshop", MouseFilter = Control.MouseFilterEnum.Stop };
		screen.AddChild(_root);
		_root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		ColorRect backdrop = new ColorRect
		{
			Color = new Color(0, 0, 0, 0.9f),
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_root.AddChild(backdrop);
		backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		_canvas = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Size = new Vector2(1920, 1080) };
		_root.AddChild(_canvas);
		// The page: a blue panel with the Before / After slots, and the gold and enchantments panel beside it.
		_canvas.AddChild(Panel(new Vector2(80, 181), new Vector2(1330, 569)));
		GoldOutline(_canvas, new Vector2(745, 469), new Vector2(1270, 458), 18, 3, 105);
		GoldOutline(_canvas, Left, Slot, 14, 3);
		GoldOutline(_canvas, Right, Slot, 14, 3);
		Place(
			Label(
				40,
				Ink,
				(item as CardModel)?.Title ?? (item as RelicModel)?.Title.GetFormattedText() ?? Text.T("Workshop")
			),
			new Vector2(735, 240),
			new Vector2(660, 56)
		);
		Place(Label(27, Ink, Text.T("Before")), new Vector2(Left.X, 272), new Vector2(260, 37));
		Place(Label(27, Ink, Text.T("After")), new Vector2(Right.X, 272), new Vector2(260, 37));
		_type = Label(30, Ink, "");
		_canvas.AddChild(
			Stepper(
				_type,
				() => Step(ref _index, -1, true),
				() => Step(ref _index, 1, true),
				260,
				new Vector2(Middle.X, 330)
			)
		);
		_change = Label(54, Ink, "–");
		Place(_change, Middle + new Vector2(0, -12), new Vector2(380, 70));
		_size = Label(30, GoldInk, "");
		Control amount = Stepper(
			_size,
			() => Step(ref _units, -1, false),
			() => Step(ref _units, 1, false),
			160,
			new Vector2(Middle.X, 580)
		);
		_less = (TextureButton)amount.GetChild(0);
		_more = (TextureButton)amount.GetChild(2);
		_canvas.AddChild(amount);
		_cost = Label(28, Affordable, "");
		Place(_cost, new Vector2(Middle.X, 640), new Vector2(320, 40));
		// Right: the gold like the top bar's counter, then the enchantments.
		ColorRect side = Panel(new Vector2(1452, 214), new Vector2(462, 536));
		_canvas.AddChild(side);
		GoldOutline(side, new Vector2(231, 268), new Vector2(434, 510), 12, 2.5f);
		HBoxContainer gold = new HBoxContainer
		{
			Alignment = BoxContainer.AlignmentMode.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Position = new Vector2(0, 36),
			Size = new Vector2(462, 90),
		};
		gold.AddThemeConstantOverride("separation", 12);
		gold.AddChild(
			new TextureRect
			{
				Texture = ResourceLoader.Load<Texture2D>("res://images/packed/common_ui/top_bar/top_bar_gold.png"),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				CustomMinimumSize = new Vector2(90, 77),
				MouseFilter = Control.MouseFilterEnum.Ignore,
			}
		);
		_gold = Label(60, GoldInk, "");
		gold.AddChild(_gold);
		side.AddChild(gold);
		side.AddChild(
			new ColorRect
			{
				Color = new Color(Gold, 0.55f),
				Position = new Vector2(52, 140),
				Size = new Vector2(358, 2),
				MouseFilter = Control.MouseFilterEnum.Ignore,
			}
		);
		Label heading = Label(28, GoldInk, item is CardModel ? Text.T("Enchantments") : "");
		heading.HorizontalAlignment = HorizontalAlignment.Center;
		heading.Position = new Vector2(0, 150);
		heading.Size = new Vector2(462, 40);
		side.AddChild(heading);
		ScrollContainer scroll = new ScrollContainer
		{
			Position = new Vector2(40, 198),
			Size = new Vector2(382, 316),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		_enchantments = new VBoxContainer { CustomMinimumSize = new Vector2(370, 0) };
		_enchantments.AddThemeConstantOverride("separation", 3);
		scroll.AddChild(_enchantments);
		side.AddChild(scroll);
		_before = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
		_after = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
		_canvas.AddChild(_before);
		_canvas.AddChild(_after);
		_confirm = Instantiate<NConfirmButton>("res://scenes/ui/confirm_button.tscn");
		Bind(_confirm, new Vector2(1760, 876));
		_canvas.AddChild(_confirm);
		_confirm.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Buy()));
		_back = Instantiate<NBackButton>("res://scenes/ui/back_button.tscn");
		Bind(_back, new Vector2(-40, 876));
		_canvas.AddChild(_back);
		_back.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Close()));
		_back.Enable();
		Resize();
		_root.Resized += Resize;
		Action refresh = () =>
		{
			if (GodotObject.IsInstanceValid(_root))
				Refresh();
		};
		Shop.Changed += refresh;
		_root.TreeExiting += () => Shop.Changed -= refresh;
		Action<Player, AbstractModel> bought = (player, item) =>
		{
			if (GodotObject.IsInstanceValid(_root))
				Sparks(player, item);
		};
		Shop.Bought += bought;
		_root.TreeExiting += () => Shop.Bought -= bought;
		_root.Modulate = new Color(1, 1, 1, 0);
		_root.CreateTween().TweenProperty(_root, "modulate:a", 1f, 0.25);
		SfxCmd.Play("event:/sfx/ui/map/map_open");
		Refresh();
	}

	// ---------------------------------------------------------------- state

	private void Step(ref int field, int delta, bool type)
	{
		int count = _values.Count;
		if (count == 0)
		{
			return;
		}
		if (type)
		{
			field = (field + delta + count) % count;
			_units = 0;
		}
		else
		{
			field = Stepped(delta);
		}
		SfxCmd.Play("event:/sfx/ui/clicks/ui_click");
		Refresh();
	}

	private void Refresh()
	{
		_values = new[] { _item, (_item as CardModel)?.Enchantment }
			.Where(t => t != null)
			.SelectMany(t =>
				Catalog
					.ValuesOf(t)
					.Where(v => Store.InUse(t, v))
					.Select(v => (Target: t, Value: v, Values: Text.SoldWith(t, v)))
			)
			// Values sold together are one entry, at the first one's place.
			.Where(p => p.Values[0] == p.Value)
			.Select(p => (p.Target, p.Values))
			.Where(p => Shop.Room(p.Target, p.Values) > 0 || Shop.Room(p.Target, p.Values, -1) > 0)
			.ToList();
		_index = _values.Count == 0 ? 0 : Math.Min(_index, _values.Count - 1);
		_gold.Text = _player.Gold.ToString();
		Show(_before, _item, default);
		bool any = _values.Count > 0;
		_type.GetParent<Control>().Visible = _size.GetParent<Control>().Visible = _cost.Visible = any;
		if (!any)
		{
			_change.Text = Text.T("NothingToUpgrade");
			_change.AddThemeFontSizeOverride("font_size", 26);
			Show(_after, _item, default);
			_confirm.Disable();
		}
		else
		{
			(AbstractModel target, List<ValueDef> group) = _values[_index];
			ValueDef v = group[0];
			int have = Store.Of(target).TryGetValue(v.Key, out int h) ? h : 0;
			_units = Clamp(target, group, _units);
			int price = Shop.PriceOf(target, group, _units);
			_type.Text = Text.Label(group, target);
			// The energy cost shows the card's own cost now (an upgrade may have changed it), not the unupgraded one.
			_change.Text =
				Store.IsCost(v.Key) && Store.CostOf(target as CardModel, v.Key) is int now
					? $"{now} → {now - _units}"
					: $"{ShownText(target, v, have)} → {ShownText(target, v, have + _units)}";
			_size.Text = (v.Sign * _units < 0 ? "−" : "+") + Math.Abs(_units);
			Light(_less, Stepped(-1) != _units);
			Light(_more, Stepped(1) != _units);
			bool affordable = price <= _player.Gold;
			_cost.Text = price == int.MaxValue ? "—" : Text.T("Gold", price.ToString("N0"));
			_cost.AddThemeColorOverride("font_color", affordable ? Affordable : Unaffordable);
			Show(_after, _item, target == _item ? (group, _units) : default);
			if (affordable && price != int.MaxValue)
			{
				_confirm.Enable();
			}
			else
			{
				_confirm.Disable();
			}
		}
		RefreshEnchantments();
	}

	private void RefreshEnchantments()
	{
		foreach (Node child in _enchantments.GetChildren())
		{
			child.QueueFree();
		}
		if (_item is not CardModel card)
		{
			return;
		}
		foreach ((EnchantmentModel model, ShopEnchantment offer) in Shop.EnchantmentsFor(card))
		{
			Button row = new Button
			{
				Text = $"{model.Title.GetFormattedText()}   {offer.Price}",
				Alignment = HorizontalAlignment.Left,
				CustomMinimumSize = new Vector2(370, 44),
				FocusMode = Control.FocusModeEnum.None,
				Disabled = offer.Price > _player.Gold,
				TooltipText = Untagged(model.DynamicDescription.GetFormattedText()),
			};
			row.AddThemeFontOverride("font", ResourceLoader.Load<Font>(Font));
			row.AddThemeFontSizeOverride("font_size", 22);
			row.AddThemeColorOverride("font_color", Ink);
			row.AddThemeColorOverride("font_hover_color", GoldInk);
			row.AddThemeColorOverride("font_disabled_color", Unaffordable);
			row.AddThemeStyleboxOverride("normal", Box(new Color(0, 0, 0, 0), 0));
			row.AddThemeStyleboxOverride("hover", Box(new Color(1, 1, 1, 0.06f), 1));
			row.AddThemeStyleboxOverride("pressed", Box(new Color(GoldInk, 0.14f), 2));
			row.AddThemeStyleboxOverride("disabled", Box(new Color(0, 0, 0, 0), 0));
			row.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
			row.Pressed += () =>
			{
				SfxCmd.Play("event:/sfx/ui/clicks/ui_click");
				Shop.Request(_player, card, "+" + model.GetType().Name, 1);
			};
			_enchantments.AddChild(row);
		}
	}

	/// <summary>A plain tooltip shows the game's text tags ([blue]0[/blue]) as written, so drop them.</summary>
	private static string Untagged(string text) =>
		System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\[/?[a-z_]+(?:=[^\]]*)?\]", "");

	/// <summary>The units to buy after pressing ← (-1) or → (1): fewer / more, and a two-way value goes past 1 to the other way.</summary>
	private int Stepped(int delta)
	{
		(AbstractModel target, List<ValueDef> group) = _values[_index];
		int units = _units + delta;
		return Clamp(target, group, units == 0 ? units + delta : units);
	}

	/// <summary>Lights an arrow that would change something, dims one that wouldn't.</summary>
	private static void Light(TextureButton arrow, bool on)
	{
		arrow.Disabled = !on;
		arrow.SelfModulate = on ? (arrow.IsHovered() ? GoldInk : Ink) : Dim;
	}

	/// <summary>
	/// Units to buy, kept within what the value has room for: 1 to 999 the usual way, or -1 to -999 the other way (two-way
	/// values only). 0 picks the usual way's first unit, or the other way's when the usual way is full.
	/// </summary>
	private static int Clamp(AbstractModel target, List<ValueDef> group, int units)
	{
		int ahead = Math.Min(999, Shop.Room(target, group)),
			back = Math.Min(999, Shop.Room(target, group, -1));
		if (units > 0 || units == 0 && ahead > 0)
		{
			return ahead > 0 ? Math.Max(1, Math.Min(units, ahead)) : -1;
		}
		return back > 0 ? -Math.Max(1, Math.Min(-units, back)) : 1;
	}

	/// <summary>The number the player sees: a paired value in its display units (25%), else the value itself.</summary>
	private static decimal Shown(ValueDef v, int units) =>
		v.PairMode == -100 ? (v.After(units) - 1) * 100
		: v.PairMode == 100 ? v.After(units) * 100
		: v.After(units) + v.Shift;

	/// <summary>The number as the page writes it: a percent where the item's text has one, a multiplier as "×2".</summary>
	private static string ShownText(AbstractModel target, ValueDef v, int units) =>
		Text.Percent(target, v, v.After(units)) is decimal percent
			? TextEdit.Format(percent) + "%"
			: (v.PairedVar == null && Values.IsMultiplier(v) ? "×" : "") + TextEdit.Format(Shown(v, units));

	private void Buy()
	{
		if (_values.Count > 0)
		{
			SfxCmd.Play("event:/sfx/ui/clicks/ui_click");
			(AbstractModel target, List<ValueDef> group) = _values[_index];
			// Reset before the request: a purchase can apply (and refresh this page) inside Request, and a reset after it
			// would leave 0 units to buy, which the next press would send and the shop would ignore.
			int units = Clamp(target, group, _units);
			_units = 0;
			Shop.Request(_player, target, group, units);
		}
	}

	private void Close()
	{
		Redraw(_screen);
		SfxCmd.Play("event:/sfx/ui/map/map_close");
		_root.MouseFilter = Control.MouseFilterEnum.Ignore;
		Tween tween = _root.CreateTween();
		tween.TweenProperty(_root, "modulate:a", 0f, 0.2);
		tween.TweenCallback(Callable.From(() => _root.QueueFree()));
	}

	/// <summary>The inspect screen under the Workshop draws its card or relic once, when it's shown: draw it again with what was bought.</summary>
	private static void Redraw(Control screen)
	{
		string method = screen switch
		{
			NInspectCardScreen => "UpdateCardDisplay",
			NInspectRelicScreen => "UpdateRelicDisplay",
			_ => null,
		};
		if (method == null || !GodotObject.IsInstanceValid(screen))
		{
			return;
		}
		try
		{
			AccessTools.Method(screen.GetType(), method)?.Invoke(screen, null);
		}
		catch (Exception ex)
		{
			Log.Warn($"Could not redraw {screen.GetType().Name}: {ex.GetBaseException().Message}");
		}
	}

	/// <summary>The game's smith sparks and sound on the Before slot (now showing the upgraded item) when this page's purchase goes through.</summary>
	private void Sparks(Player player, AbstractModel item)
	{
		if (player != _player || (item != _item && item != (_item as CardModel)?.Enchantment))
		{
			return;
		}
		NCardSmithVfx sparks = NCardSmithVfx.Create(Array.Empty<CardModel>());
		if (sparks != null)
		{
			sparks.Position = Left;
			sparks.Scale = new Vector2(0.7f, 0.7f);
			_canvas.AddChild(sparks);
		}
	}

	// ---------------------------------------------------------------- the Before / After slots

	/// <summary>Shows the item in a slot: a card as the game draws it, a relic as its icon, name and description; with <paramref name="buy"/> units added to a copy.</summary>
	private void Show(Control slot, AbstractModel item, (List<ValueDef> Values, int Units) buy)
	{
		foreach (Node child in slot.GetChildren())
		{
			child.QueueFree();
		}
		AbstractModel shown = item;
		if (buy.Values != null)
		{
			try
			{
				shown = item.MutableClone();
				buy.Values.ForEach(v => Store.Add(shown, v, buy.Units));
				Text.Preview(shown, item, buy.Values[0].Key);
			}
			catch (Exception ex)
			{
				Log.Warn("Could not preview the upgrade: " + ex.Message);
				shown = item;
			}
		}
		Vector2 center = slot == _before ? Left : Right;
		if (shown is CardModel card)
		{
			NCard n = NCard.Create(card);
			slot.AddChild(n);
			n.UpdateVisuals(PileType.Deck, buy.Values != null ? CardPreviewMode.Upgrade : CardPreviewMode.Normal);
			n.Position = center;
			n.Scale = new Vector2(0.7f, 0.7f);
		}
		else if (shown is RelicModel relic)
		{
			slot.AddChild(
				new TextureRect
				{
					Texture = relic.BigIcon,
					ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
					StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
					MouseFilter = Control.MouseFilterEnum.Ignore,
					Position = center - Slot / 2 + new Vector2((Slot.X - 110) / 2, 16),
					Size = new Vector2(110, 110),
				}
			);
			RichTextLabel body = new RichTextLabel
			{
				BbcodeEnabled = true,
				ScrollActive = false,
				MouseFilter = Control.MouseFilterEnum.Ignore,
				Position = center - Slot / 2 + new Vector2(14, 140),
				Size = new Vector2(Slot.X - 28, Slot.Y - 150),
				Text = "[center]" + Markup(relic.DynamicDescription.GetFormattedText()) + "[/center]",
			};
			foreach (string name in new[] { "normal_font", "bold_font", "italics_font", "bold_italics_font" })
			{
				body.AddThemeFontOverride(name, ResourceLoader.Load<Font>(Font));
				body.AddThemeFontSizeOverride(name + "_size", 19);
			}
			body.AddThemeColorOverride("default_color", Ink);
			body.AddThemeColorOverride("font_outline_color", Rim);
			body.AddThemeConstantOverride("outline_size", 3);
			slot.AddChild(body);
		}
	}

	/// <summary>The game's description colour tags as BBCode colours.</summary>
	private static string Markup(string value)
	{
		foreach (
			(string tag, string hex) in new[]
			{
				("green", "80d4a0"),
				("red", "ff9494"),
				("gold", "eacb83"),
				("blue", "8ecbff"),
			}
		)
		{
			value = value.Replace("[" + tag + "]", "[color=#" + hex + "]").Replace("[/" + tag + "]", "[/color]");
		}
		return value;
	}

	// ---------------------------------------------------------------- drawing

	private const string PanelShader =
		@"shader_type canvas_item;
uniform vec2 size = vec2(400.0, 400.0);
uniform float radius = 16.0;
uniform vec3 royal = vec3(0.215, 0.345, 0.660);
uniform vec3 ink = vec3(0.055, 0.090, 0.200);
float rbox(vec2 p, vec2 b, float r) { vec2 q = abs(p) - b + r; return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r; }
void fragment() {
    float d = rbox(UV * size - size * 0.5, size * 0.5, radius);
    COLOR = vec4(mix(ink, royal, smoothstep(3.0, 4.5, -d)), 1.0 - smoothstep(-0.5, 0.5, d));
}";

	/// <summary>A flat blue panel with rounded corners and a thin dark rim.</summary>
	private static ColorRect Panel(Vector2 position, Vector2 size)
	{
		ShaderMaterial m = new ShaderMaterial { Shader = new Shader { Code = PanelShader } };
		m.SetShaderParameter("size", size);
		return new ColorRect
		{
			Material = m,
			Position = position,
			Size = size,
			MouseFilter = Control.MouseFilterEnum.Stop,
		};
	}

	/// <summary>A gold rounded outline, optionally with a gap at the top for a heading (two small diamonds mark its ends).</summary>
	private static void GoldOutline(
		Control parent,
		Vector2 center,
		Vector2 size,
		float radius,
		float width,
		float gap = 0
	)
	{
		Vector2 half = size / 2;
		Line2D line = new Line2D
		{
			Width = width,
			DefaultColor = Gold,
			JointMode = Line2D.LineJointMode.Round,
			BeginCapMode = Line2D.LineCapMode.Round,
			EndCapMode = Line2D.LineCapMode.Round,
			Position = center,
			Antialiased = true,
		};
		line.AddPoint(new Vector2(gap, -half.Y));
		Vector2[] corners =
		{
			new Vector2(half.X - radius, -half.Y + radius),
			new Vector2(half.X - radius, half.Y - radius),
			new Vector2(-half.X + radius, half.Y - radius),
			new Vector2(-half.X + radius, -half.Y + radius),
		};
		for (int i = 0; i < 4; i++)
		{
			for (int j = 0; j <= 8; j++)
			{
				float a = Mathf.DegToRad(-90 + i * 90 + j * 90 / 8f);
				line.AddPoint(corners[i] + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius);
			}
		}
		line.AddPoint(new Vector2(-gap, -half.Y));
		parent.AddChild(line);
		foreach (float x in gap > 0 ? new[] { gap, -gap } : Array.Empty<float>())
		{
			Vector2 p = center + new Vector2(x, -half.Y);
			parent.AddChild(
				new Polygon2D
				{
					Polygon = new[]
					{
						p + new Vector2(0, -7),
						p + new Vector2(7, 0),
						p + new Vector2(0, 7),
						p + new Vector2(-7, 0),
					},
					Color = Gold,
				}
			);
		}
	}

	private static StyleBoxFlat Box(Color fill, int width) =>
		new StyleBoxFlat
		{
			BgColor = fill,
			BorderColor = new Color(GoldInk, width > 0 ? 0.8f : 0),
			BorderWidthLeft = width,
			BorderWidthRight = width,
			BorderWidthTop = width,
			BorderWidthBottom = width,
			CornerRadiusTopLeft = 8,
			CornerRadiusTopRight = 8,
			CornerRadiusBottomLeft = 8,
			CornerRadiusBottomRight = 8,
			ContentMarginLeft = 10,
		};

	private static Label Label(int size, Color color, string text)
	{
		Label l = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
		l.AddThemeFontOverride("font", ResourceLoader.Load<Font>(Font));
		l.AddThemeFontSizeOverride("font_size", size);
		l.AddThemeColorOverride("font_color", color);
		l.AddThemeColorOverride("font_outline_color", Rim);
		l.AddThemeConstantOverride("outline_size", Math.Max(3, size / 7));
		return l;
	}

	private void Place(Label label, Vector2 center, Vector2 size)
	{
		label.HorizontalAlignment = HorizontalAlignment.Center;
		label.VerticalAlignment = VerticalAlignment.Center;
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		label.Size = size;
		label.Position = center - size / 2;
		_canvas.AddChild(label);
	}

	/// <summary>A label between the game's small left / right arrows.</summary>
	private static Control Stepper(Label label, Action left, Action right, float width, Vector2 center)
	{
		HBoxContainer row = new HBoxContainer
		{
			Alignment = BoxContainer.AlignmentMode.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Position = center - new Vector2(300, 28),
			Size = new Vector2(600, 56),
		};
		row.AddThemeConstantOverride("separation", 14);
		label.CustomMinimumSize = new Vector2(width, 0);
		label.HorizontalAlignment = HorizontalAlignment.Center;
		row.AddChild(Arrow("res://images/atlases/ui_atlas.sprites/settings_tiny_left_arrow.tres", left));
		row.AddChild(label);
		row.AddChild(Arrow("res://images/atlases/ui_atlas.sprites/settings_tiny_right_arrow.tres", right));
		return row;
	}

	private static TextureButton Arrow(string texture, Action pressed)
	{
		TextureButton b = new TextureButton
		{
			TextureNormal = ResourceLoader.Load<Texture2D>(texture),
			StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered,
			IgnoreTextureSize = true,
			CustomMinimumSize = new Vector2(44, 44),
			SelfModulate = Ink,
		};
		b.MouseEntered += () => b.SelfModulate = b.Disabled ? Dim : GoldInk;
		b.MouseExited += () => b.SelfModulate = b.Disabled ? Dim : Ink;
		b.Pressed += pressed;
		return b;
	}

	private static T Instantiate<T>(string scene)
		where T : Node => ResourceLoader.Load<PackedScene>(scene).Instantiate<T>();

	/// <summary>Fits the 1920×1080 page in the screen, centred.</summary>
	private void Resize()
	{
		float scale = Math.Max(0, Math.Min(_root.Size.X / 1920, _root.Size.Y / 1080));
		_canvas.Scale = new Vector2(scale, scale);
		_canvas.Position = new Vector2((_root.Size.X - 1920 * scale) / 2, (_root.Size.Y - 1080 * scale) / 2);
		Refresh(_confirm);
		Refresh(_back);
	}

	// ---------------------------------------------------------------- the game's confirm / back buttons on a scaled page

	/// <summary>The game's buttons place themselves on the screen edge; on this page they keep a position on the canvas.</summary>
	private static void Bind(NButton button, Vector2 position)
	{
		button.SetMeta("tinker_local_position", position);
		button.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
	}

	private static void Refresh(NButton button)
	{
		if (
			button == null
			|| !GodotObject.IsInstanceValid(button)
			|| !button.HasMeta("tinker_local_position")
			|| !button.IsInsideTree()
		)
		{
			return;
		}
		Vector2 at = button.GetMeta("tinker_local_position").AsVector2();
		bool back = button is NBackButton;
		Vector2 hidden = at + new Vector2(back ? -180 : 180, 0);
		Transform2D t = ((Control)button.GetParent()).GetGlobalTransform();
		Type type = button.GetType();
		(AccessTools.Field(type, "_moveTween")?.GetValue(button) as Tween)?.Kill();
		AccessTools.Field(type, "_showPos")?.SetValue(button, back ? t * at : at);
		AccessTools.Field(type, "_hidePos")?.SetValue(button, back ? t * hidden : hidden);
		button.Position = button.IsEnabled ? at : hidden;
	}

	/// <summary>On this page the game's confirm and back buttons keep their canvas position when the window changes.</summary>
	[HarmonyPatch]
	private static class PositionPatch
	{
		private static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
			new[]
			{
				AccessTools.Method(typeof(NConfirmButton), "OnWindowChange"),
				AccessTools.Method(typeof(NBackButton), "OnWindowChange"),
			};

		private static bool Prefix(NButton __instance) =>
			!__instance.HasMeta("tinker_local_position") || Skip(__instance);

		private static bool Skip(NButton button)
		{
			Refresh(button);
			return false;
		}
	}

	// ---------------------------------------------------------------- the Tinker button on the inspect screens

	/// <summary>Adds (or updates) the Tinker button, bottom right, for the card or relic the screen shows.</summary>
	private static void Attach(Control screen, AbstractModel item)
	{
		Player player = (item as CardModel)?.Owner ?? (item as RelicModel)?.Owner;
		bool mine =
			player != null
			&& LocalContext.IsMe(player)
			&& (item is CardModel c ? player.Deck.Cards.Contains(c) : player.Relics.Contains(item as RelicModel));
		Button button = screen.GetNodeOrNull<Button>("TinkerButton");
		if (button == null)
		{
			button = new Button
			{
				Name = "TinkerButton",
				Text = Text.T("Tinker"),
				CustomMinimumSize = new Vector2(240, 70),
				FocusMode = Control.FocusModeEnum.None,
			};
			button.AddThemeFontOverride("font", ResourceLoader.Load<Font>(Font));
			button.AddThemeFontSizeOverride("font_size", 34);
			button.AddThemeColorOverride("font_color", Ink);
			button.AddThemeColorOverride("font_hover_color", GoldInk);
			foreach ((string state, float a) in new[] { ("normal", 0.95f), ("hover", 1f), ("pressed", 0.8f) })
			{
				StyleBoxFlat box = Box(new Color(0.13f, 0.21f, 0.42f, a), 3);
				box.ContentMarginLeft = 0;
				button.AddThemeStyleboxOverride(state, box);
			}
			button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
			screen.AddChild(button);
			button.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
			button.Position = screen.Size - new Vector2(300, 130);
			button.Pressed += () =>
			{
				if (Current(screen) is (AbstractModel it, Player pl))
					new Workshop(screen, it, pl);
			};
		}
		Items[screen] = (item, player);
		button.Visible =
			mine
			&& (
				Catalog.ValuesOf(item).Count > 0
				|| (item is CardModel card && (Shop.EnchantmentsFor(card).Count > 0 || card.Enchantment != null))
			);
	}

	/// <summary>The item each inspect screen shows now.</summary>
	private static readonly Dictionary<Control, (AbstractModel, Player)> Items =
		new Dictionary<Control, (AbstractModel, Player)>();

	private static (AbstractModel, Player)? Current(Control screen) => Items.TryGetValue(screen, out var x) ? x : null;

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
