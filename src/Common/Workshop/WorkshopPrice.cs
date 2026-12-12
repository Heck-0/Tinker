using System;

namespace Tinker.Common;

/// <summary>
/// The Workshop's gold price for an upgrade. See docs/TINKER_DESIGN.md.
///
///   total(n) = max(1, round(rate × e^exponent(n)))     what it costs to take a value from its base to n units
///   price    = total(before + units) − total(before)    (total(0) = 0), at least 1
///
/// where the exponent is the cost of the value's whole upgrade (<see cref="UpgradeCost"/> for cards,
/// Rules.Exponent for relics: its size next to the base value, and the item's other upgrades) and
/// rate is the "Gold per upgrade" setting. Because each purchase pays the difference, buying +4 at once costs the
/// same as +1 four times. A first small upgrade costs about the rate; with no ceiling on the total.
/// </summary>
public static class WorkshopPrice
{
    /// <summary>
    /// A purchase's price: the total for the value after it, less the total already paid to reach where it is now
    /// (<paramref name="exponentBefore"/> null = not upgraded yet). int.MaxValue if the total is out of reach.
    /// </summary>
    public static int Difference(double? exponentBefore, double exponentAfter, int rate)
    {
        int after = Gold(exponentAfter, rate);
        if (after == int.MaxValue)
        {
            return int.MaxValue;
        }
        int before = exponentBefore.HasValue ? Gold(exponentBefore.Value, rate) : 0;
        return Math.Max(1, after - before);
    }

    public static int Gold(double exponent, int rate)
    {
        double gold = rate * Math.Exp(exponent);
        if (!(gold < int.MaxValue))
        {
            return int.MaxValue;
        }
        return Math.Max(1, (int)Math.Round(gold, MidpointRounding.AwayFromZero));
    }
}
