using System;
using System.Globalization;

namespace Tinker.Common;

/// <summary>
/// A Workshop purchase, as sent to the other players in co-op (Op values are the <c>WorkshopFlow.Op*</c> constants):
/// <list type="bullet">
/// <item>card upgrade (1): Index = deck position, Attribute = upgrade, Units = size.</item>
/// <item>relic upgrade (2): Id = relic id, Index = copy, Attribute = upgrade, Units = size.</item>
/// <item>card enchantment (3): Index = deck position, Id = enchantment id, Units = amount.</item>
/// </list>
/// </summary>
internal sealed record WorkshopPurchase(int Op, int Index, string Id, int Attribute, int Units)
{
    /// <summary>The console command that applies a purchase in combat (<c>WorkshopBuyCmd</c>).</summary>
    public const string CommandName = "tinker-buy";

    /// <summary>Written in place of an empty id, since the console drops empty arguments.</summary>
    private const string NoId = "-";

    /// <summary>
    /// The console command line for this purchase, or null if the id can't be written as one argument (the
    /// console splits a command on spaces), or would read back as no id.
    /// </summary>
    public string ToCommand()
    {
        string id = Id ?? "";
        if (id == NoId || id.AsSpan().IndexOfAny(" \t\r\n") >= 0)
        {
            return null;
        }
        return string.Join(" ", CommandName, Int(Op), Int(Index), (id == "") ? NoId : id, Int(Attribute), Int(Units));
    }

    /// <summary>
    /// Reads the arguments of a <see cref="CommandName"/> command (without the name), as the console passes them:
    /// split on spaces, empty ones dropped. False if they aren't five, or a number doesn't read.
    /// </summary>
    public static bool TryParseArgs(string[] args, out WorkshopPurchase purchase)
    {
        purchase = null;
        if (args == null || args.Length != 5
            || !TryInt(args[0], out int op) || !TryInt(args[1], out int index)
            || !TryInt(args[3], out int attribute) || !TryInt(args[4], out int units)
            || string.IsNullOrEmpty(args[2]))
        {
            return false;
        }
        purchase = new WorkshopPurchase(op, index, (args[2] == NoId) ? "" : args[2], attribute, units);
        return true;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool TryInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
}
