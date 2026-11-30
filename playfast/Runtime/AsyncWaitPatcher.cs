using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;

namespace PlayFast;

internal sealed class WaitRule
{
    internal readonly Type DeclaringType;
    internal readonly string MethodName;
    internal readonly Type[]? ParamTypes;
    internal readonly int ExpectedCustomCount;
    internal readonly int ExpectedWaitCount;
    internal readonly MethodInfo? CustomReplacement;
    internal readonly MethodInfo? Wait2Replacement;
    internal readonly MethodInfo? Wait3Replacement;

    internal WaitRule(
        Type declaringType,
        string methodName,
        Type[]? paramTypes,
        int expectedCustomCount,
        int expectedWaitCount,
        MethodInfo? customReplacement,
        MethodInfo? wait2Replacement,
        MethodInfo? wait3Replacement)
    {
        DeclaringType = declaringType;
        MethodName = methodName;
        ParamTypes = paramTypes;
        ExpectedCustomCount = expectedCustomCount;
        ExpectedWaitCount = expectedWaitCount;
        CustomReplacement = customReplacement;
        Wait2Replacement = wait2Replacement;
        Wait3Replacement = wait3Replacement;
    }

    internal string Label => $"{DeclaringType.Name}.{MethodName}()";
}

/// <summary>
/// Replaces targeted Cmd.Wait / Cmd.CustomScaledWait call operands inside compiler-generated
/// async state machines (discovered via [AsyncStateMachine], never hardcoded d__NN names).
/// Every replacement has the exact stack signature of the original Cmd call, so no stack
/// manipulation occurs, and preflight checks every target method, state machine, and exact
/// call count before Harmony patches anything.
/// </summary>
internal static class AsyncWaitPatcher
{
    private static readonly MethodInfo? CmdWait2 =
        AccessTools.Method(typeof(Cmd), "Wait", new[] { typeof(float), typeof(bool) });

    private static readonly MethodInfo? CmdWait3 =
        AccessTools.Method(typeof(Cmd), "Wait", new[] { typeof(float), typeof(CancellationToken), typeof(bool) });

    private static readonly MethodInfo? CmdCustomScaledWait =
        AccessTools.Method(typeof(Cmd), "CustomScaledWait",
            new[] { typeof(float), typeof(float), typeof(bool), typeof(CancellationToken) });

    private static readonly Dictionary<MethodBase, WaitRule> RulesByMoveNext = new();

    internal static IReadOnlyList<string> FindMissing(IReadOnlyList<WaitRule> rules)
    {
        var missing = new List<string>();
        if (CmdWait2 == null) missing.Add("Cmd.Wait(float, bool)");
        if (CmdWait3 == null) missing.Add("Cmd.Wait(float, CancellationToken, bool)");
        if (CmdCustomScaledWait == null) missing.Add("Cmd.CustomScaledWait(float, float, bool, CancellationToken)");
        if (missing.Count > 0)
            return missing;

        foreach (WaitRule rule in rules)
        {
            MethodInfo? moveNext = ResolveMoveNext(rule, missing);
            if (moveNext == null)
                continue;

            int customCount = 0;
            int waitCount = 0;
            foreach (CodeInstruction inst in PatchProcessor.GetOriginalInstructions(moveNext))
            {
                if (inst.opcode != OpCodes.Call || inst.operand is not MethodInfo callee)
                    continue;
                if (callee == CmdCustomScaledWait)
                    customCount++;
                else if (callee == CmdWait2 || callee == CmdWait3)
                    waitCount++;
            }

            if (rule.CustomReplacement != null && customCount != rule.ExpectedCustomCount)
            {
                missing.Add($"{rule.Label} MoveNext CustomScaledWait count={customCount} (expected {rule.ExpectedCustomCount})");
            }
            if ((rule.Wait2Replacement != null || rule.Wait3Replacement != null) && waitCount != rule.ExpectedWaitCount)
            {
                missing.Add($"{rule.Label} MoveNext Wait count={waitCount} (expected {rule.ExpectedWaitCount})");
            }
        }

        return missing;
    }

    internal static void ApplyAll(Harmony harmony, IReadOnlyList<WaitRule> rules)
    {
        RulesByMoveNext.Clear();
        var transpiler = new HarmonyMethod(typeof(AsyncWaitPatcher), nameof(TranspileMoveNext));
        var unused = new List<string>();

        foreach (WaitRule rule in rules)
        {
            MethodInfo? moveNext = ResolveMoveNext(rule, unused);
            if (moveNext == null)
                throw new InvalidOperationException($"[PlayFast] Could not resolve async MoveNext for {rule.Label}");

            RulesByMoveNext[moveNext] = rule;
            harmony.Patch(moveNext, transpiler: transpiler);
        }
    }

    private static MethodInfo? ResolveMoveNext(WaitRule rule, List<string> missing)
    {
        MethodInfo? asyncMethod = rule.ParamTypes == null
            ? AccessTools.Method(rule.DeclaringType, rule.MethodName)
            : AccessTools.Method(rule.DeclaringType, rule.MethodName, rule.ParamTypes);
        if (asyncMethod == null)
        {
            missing.Add(rule.Label);
            return null;
        }

        var attr = asyncMethod.GetCustomAttribute<AsyncStateMachineAttribute>();
        if (attr?.StateMachineType == null)
        {
            missing.Add($"{rule.Label} missing [AsyncStateMachine]");
            return null;
        }

        MethodInfo? moveNext = attr.StateMachineType.GetMethod(
            "MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (moveNext == null)
        {
            missing.Add($"{rule.Label} state machine missing MoveNext()");
            return null;
        }

        return moveNext;
    }

    private static IEnumerable<CodeInstruction> TranspileMoveNext(
        IEnumerable<CodeInstruction> instructions,
        MethodBase original)
    {
        if (!RulesByMoveNext.TryGetValue(original, out WaitRule? rule))
            throw new InvalidOperationException($"[PlayFast] No WaitRule registered for {original.DeclaringType?.FullName}.{original.Name}");

        int replacedCustom = 0;
        int replacedWait = 0;

        foreach (CodeInstruction inst in instructions)
        {
            if (inst.opcode == OpCodes.Call && inst.operand is MethodInfo callee)
            {
                if (callee == CmdCustomScaledWait && rule.CustomReplacement != null)
                {
                    inst.operand = rule.CustomReplacement;
                    replacedCustom++;
                }
                else if (callee == CmdWait2 && rule.Wait2Replacement != null)
                {
                    inst.operand = rule.Wait2Replacement;
                    replacedWait++;
                }
                else if (callee == CmdWait3 && rule.Wait3Replacement != null)
                {
                    inst.operand = rule.Wait3Replacement;
                    replacedWait++;
                }
            }
            yield return inst;
        }

        if (rule.CustomReplacement != null && replacedCustom != rule.ExpectedCustomCount)
        {
            throw new InvalidOperationException(
                $"[PlayFast] {rule.Label} replaced {replacedCustom} CustomScaledWait calls (expected {rule.ExpectedCustomCount})");
        }
        if ((rule.Wait2Replacement != null || rule.Wait3Replacement != null) && replacedWait != rule.ExpectedWaitCount)
        {
            throw new InvalidOperationException(
                $"[PlayFast] {rule.Label} replaced {replacedWait} Wait calls (expected {rule.ExpectedWaitCount})");
        }
    }
}
