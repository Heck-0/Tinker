using System;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

namespace Tinker.Card;

/// <summary>
/// A Workshop purchase made in combat, run as a game action so every player's game applies it at the same point.
///
/// In combat, co-op games compare a checksum of the whole combat state (gold, cards, relics) after every action
/// and drop a player whose state differs, so a purchase can't be applied whenever a message arrives. Mods can't
/// add their own synced action types, but the game runs networked console commands as synced actions
/// (<c>ConsoleCmdGameAction</c>) and loads console commands from mods. <see cref="WorkshopFlow"/> enqueues
/// this command; the host orders it with everyone's other actions. During the enemy turn the game holds it until
/// the next player turn.
///
/// Arguments: op, index, id ("-" for none), attribute, units (see <see cref="WorkshopPurchase"/>). The buyer is
/// the player who issued the command.
/// </summary>
public sealed class WorkshopBuyCmd : AbstractConsoleCmd
{
    // Must stay networked (or co-op games apply it at different times and desync) and not debug-only (or the run
    // is marked as using debug tools). tools/tests checks both on the built DLL.
    public override string CmdName => WorkshopPurchase.CommandName;

    public override string Args => "<op:int> <index:int> <id> <attribute:int> <units:int>";

    public override string Description => "Tinker: applies a Workshop purchase (used by the Workshop in combat).";

    public override bool IsNetworked => true;

    public override bool DebugOnly => false;

    public override CmdResult Process(Player issuingPlayer, string[] args)
    {
        if (issuingPlayer == null)
        {
            return new CmdResult(success: false, "No player.");
        }
        if (!WorkshopPurchase.TryParseArgs(args, out WorkshopPurchase purchase))
        {
            return new CmdResult(success: false, "Usage: " + CmdName + " " + Args);
        }
        Task task = WorkshopFlow.ApplyQueued(issuingPlayer, purchase);
        return new CmdResult(task, success: true);
    }
}
