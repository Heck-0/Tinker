using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace Tinker.Tests;

/// <summary>
/// The in-combat Workshop purchase, sent as the console command <c>tinker-buy</c> so co-op games apply it at the
/// same point (see WorkshopBuyCmd and docs/TINKER_DESIGN.md).
/// </summary>
public class WorkshopCommandTests
{
    /// <summary>What the game does with a networked command line before the command sees it (DevConsole.ProcessNetCommand).</summary>
    private static (string Name, string[] Args) AsTheConsoleReadsIt(string line)
    {
        string[] tokens = line.Split(' ');
        return (tokens[0], tokens.Skip(1).Where(a => !string.IsNullOrWhiteSpace(a)).ToArray());
    }

    public static TheoryData<int, int, string, int, int> Purchases => new TheoryData<int, int, string, int, int>
    {
        { 1, 0, "", 0, 1 },                       // card upgrade, first card, first upgrade
        { 1, 37, "", 5, 12 },                     // card upgrade, bigger numbers
        { 2, 1, "BURNING_BLOOD", 2, 3 },          // relic upgrade, second copy
        { 2, 0, "MyMod-Relic_v2.Thing", 0, 250 }, // a mod's relic id, with punctuation
        { 3, 4, "Sharp", 0, 2 },                  // enchantment
        { 1, -1, "", -3, 2147483647 },            // odd values still read back the same
    };

    [Theory]
    [MemberData(nameof(Purchases))]
    public void CommandReadsBackAsTheSamePurchase(int op, int index, string id, int attribute, int units)
    {
        var purchase = new WorkshopPurchase(op, index, id, attribute, units);

        string line = purchase.ToCommand();

        Assert.NotNull(line);
        var (name, args) = AsTheConsoleReadsIt(line);
        Assert.Equal(WorkshopPurchase.CommandName, name);
        Assert.True(WorkshopPurchase.TryParseArgs(args, out WorkshopPurchase back), "didn't parse: " + line);
        Assert.Equal(purchase, back);
    }

    [Fact]
    public void NullIdIsWrittenAsNoId()
    {
        var (_, args) = AsTheConsoleReadsIt(new WorkshopPurchase(1, 2, null, 3, 4).ToCommand());

        Assert.True(WorkshopPurchase.TryParseArgs(args, out WorkshopPurchase back));
        Assert.Equal(new WorkshopPurchase(1, 2, "", 3, 4), back);
    }

    [Theory]
    [InlineData("Two Words")]
    [InlineData(" Leading")]
    [InlineData("Tab\tInside")]
    [InlineData("Line\nBreak")]
    [InlineData("-")]
    public void IdsThatWouldNotReadBackAreRefused(string id)
    {
        Assert.Null(new WorkshopPurchase(2, 0, id, 0, 1).ToCommand());
    }

    /// <summary>Arguments separated by "|" ("" = none), so empty ones can be written.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("1|0|-|0")]
    [InlineData("1|0|-|0|1|extra")]
    [InlineData("x|0|-|0|1")]
    [InlineData("1|0|-|0|1.5")]
    [InlineData("1|0||0|1")]
    [InlineData("1|0|-|0|99999999999")]
    public void BadArgumentsAreRejected(string joined)
    {
        string[] args = (joined == "") ? new string[0] : joined.Split('|');
        Assert.False(WorkshopPurchase.TryParseArgs(args, out WorkshopPurchase purchase));
        Assert.Null(purchase);
    }

    [Fact]
    public void NullArgumentsAreRejected()
    {
        Assert.False(WorkshopPurchase.TryParseArgs(null, out _));
    }

    /// <summary>The mod as built (bin/Release/tinker.dll), or null if it hasn't been built.</summary>
    private static string ModDll
    {
        get
        {
            string dll = Path.Combine(Repo.Root, "bin", "Release", "tinker.dll");
            return File.Exists(dll) ? dll : null;
        }
    }

    /// <summary>The constant a property getter returns, if its body is just "push a constant; return".</summary>
    private static object ConstantReturned(TypeDefinition type, string property)
    {
        MethodDefinition getter = type.Properties.Single(p => p.Name == property).GetMethod;
        var body = getter.Body.Instructions.Where(i => i.OpCode != OpCodes.Nop).ToList();
        Assert.True(body.Count == 2 && body[1].OpCode == OpCodes.Ret,
            $"{type.Name}.{property} should return a constant; its IL is:\n" + string.Join("\n", getter.Body.Instructions));
        Instruction push = body[0];
        if (push.OpCode == OpCodes.Ldc_I4_0) return false;
        if (push.OpCode == OpCodes.Ldc_I4_1) return true;
        if (push.OpCode == OpCodes.Ldstr) return push.Operand;
        throw new Xunit.Sdk.XunitException($"{type.Name}.{property}: unexpected {push}");
    }

    /// <summary>
    /// The game only syncs the command between co-op players if it is networked; if it were debug-only, every run
    /// that used the Workshop in combat would be marked as using debug tools. The game finds it by reflection, so it
    /// also has to be a public, concrete console command with a public parameterless constructor.
    /// Run "dotnet build -c Release" first; skipped if the mod hasn't been built.
    /// </summary>
    [SkippableFact]
    public void BuiltCommandIsNetworkedAndNotDebugOnly()
    {
        Skip.If(ModDll == null, "bin/Release/tinker.dll not built");
        using var module = ModuleDefinition.ReadModule(ModDll);
        TypeDefinition cmd = module.Types.SingleOrDefault(t => t.FullName == "Tinker.Card.WorkshopBuyCmd");
        Assert.NotNull(cmd);

        Assert.True(cmd.IsPublic && !cmd.IsAbstract, "WorkshopBuyCmd must be public and concrete");
        Assert.Equal("MegaCrit.Sts2.Core.DevConsole.ConsoleCommands.AbstractConsoleCmd", cmd.BaseType.FullName);
        Assert.Contains(cmd.Methods, m => m.IsConstructor && !m.IsStatic && m.IsPublic && !m.HasParameters);

        Assert.Equal(true, ConstantReturned(cmd, "IsNetworked"));
        Assert.Equal(false, ConstantReturned(cmd, "DebugOnly"));
        Assert.Equal(WorkshopPurchase.CommandName, ConstantReturned(cmd, "CmdName"));
    }
}
