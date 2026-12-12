using System;
using BaseLib.Config;
using BaseLib.Config.UI;
using Godot;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.addons.mega_text;

namespace Tinker;

/// <summary>
/// The settings menu (BaseLib mod config, saved as Tinker.cfg): the Workshop's gold per upgrade, and the
/// enchantments it sells for cards. Both read and write the card side's settings object (CardSettings).
/// A Tinker.cfg from an older version may still hold Preset and Difficulty; BaseLib ignores keys it doesn't know.
/// </summary>
internal sealed class Config : SimpleModConfig
{
    /// <summary>BaseLib names the file after the class's root namespace: Tinker.cfg.</summary>
    public const string FileName = "Tinker";

    private static Control _container;

    [ConfigIgnore]
    public static Config Instance { get; private set; }

    public Config()
    {
        Instance = this;
        Changed();
    }

    // ---------------------------------------------------------------- the Workshop

    [ConfigSection("SectionWorkshop")]
    [ConfigSlider(5.0, 100.0, 5.0)]
    [ConfigHoverTip(true)]
    public static int WorkshopGoldRate
    {
        get => Card.WorkshopGoldRate;
        set { Card.WorkshopGoldRate = value; Changed(); }
    }

    [ConfigSection("SectionEnchantments")]
    [ConfigHoverTip(true)]
    public static bool EnchantmentsEnabled
    {
        get => Card.EnchantmentsEnabled;
        set { Card.EnchantmentsEnabled = value; Changed(); }
    }

    // ---------------------------------------------------------------- plumbing

    /// <summary>The card half's settings object (applied live; in co-op the host's copy is used instead).</summary>
    private static CardSettings Card => Tinker.Card.Settings.Local;

    /// <summary>The font the menu uses, so the card graphs match it.</summary>
    private static Font FindFont(Node root)
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is RichTextLabel richText && richText.HasThemeFontOverride("normal_font"))
            {
                return richText.GetThemeFont("normal_font");
            }
            if (child is Label label && label.HasThemeFontOverride("font"))
            {
                return label.GetThemeFont("font");
            }
            Font font = FindFont(child);
            if (font != null)
            {
                return font;
            }
        }
        return null;
    }

    /// <summary>Puts a control at the top of a collapsible section (or at the end of the menu if it isn't found).</summary>
    private static void InsertIntoSection(Control root, string section, Control control)
    {
        Node node = root.FindChild("SectionLabel_" + section, recursive: true, owned: false);
        while (node != null && node is not NConfigCollapsibleSection)
        {
            node = node.GetParent();
        }
        if (node is NConfigCollapsibleSection { ContentContainer: not null } collapsible)
        {
            collapsible.ContentContainer.AddChild(control);
            collapsible.ContentContainer.MoveChild(control, 0);
        }
        else
        {
            root.AddChild(control);
            GD.PushWarning("[Tinker] Section " + section + " not found; graph added at the end.");
        }
    }

    /// <summary>After any value change: keeps the values in range.</summary>
    private static void Changed()
    {
        Tinker.Card.Settings.LocalChanged();
    }

    protected override void RestoreDefaultsNoConfirm()
    {
        Card.CopyFrom(CardSettings.Default());
        Changed();
        Save();
        ConfigReloaded();
    }

    public override void SetupConfigUI(Control container)
    {
        Text.Install();
        base.SetupConfigUI(container);
        _container = container;

        MegaRichTextLabel note = ModConfig.CreateRawLabelControl(Lang.T(
            "Workshop prices come from the gold per upgrade and the price table (balance.jsonc). Co-op uses the host's settings."), 23);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        note.CustomMinimumSize = new Vector2(700f, 80f);
        container.AddChild(note);
        container.MoveChild(note, 0);
    }
}
