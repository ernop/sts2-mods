using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.ExceptionServices;
using System.Threading;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.Timeline;

namespace PlayFast;

/// <summary>
/// Owns Play Fast's all-or-nothing Harmony lifecycle. A game update that moves a hook or
/// changes an async wait call count leaves the unmodified game running and records every
/// missing member in the log. Independent copy from FlatMap and DeckView.
/// </summary>
internal static class ModRuntime
{
    internal const string HarmonyId = "ernes.playfast";

    private static Harmony? _harmony;

    internal static bool Enabled { get; private set; }
#pragma warning disable CS0067
    internal static event Action? Disabled;
#pragma warning restore CS0067

    internal static bool TryEnable(Assembly assembly)
    {
        var missing = new List<string>();
        try
        {
            missing.AddRange(HookCatalog.FindMissing());
            missing.AddRange(CompiledReferences.FindUnresolved(assembly));
        }
        catch (Exception ex)
        {
#if !PUBLIC_BUILD
            Log.Error($"[PlayFast] STRICT (dev) build: compatibility preflight threw: {ex}");
            throw new InvalidOperationException("[PlayFast] STRICT (dev) build: compatibility preflight threw — fix HookCatalog or CompiledReferences.", ex);
#else
            LogDisabled($"compatibility preflight failed: {ex}");
            return false;
#endif
        }
        if (missing.Count > 0)
        {
            string list = string.Join(", ", missing);
#if !PUBLIC_BUILD
            Log.Error($"[PlayFast] STRICT (dev) build: preflight found missing hooks: {list}");
            throw new InvalidOperationException($"[PlayFast] STRICT (dev) build: preflight found missing hooks: {list}");
#else
            LogDisabled("incompatible game build; missing hooks: " + list);
            return false;
#endif
        }

        _harmony = new Harmony(HarmonyId);
        try
        {
            _harmony.PatchAll(assembly);
            AsyncWaitPatcher.ApplyAll(_harmony, WaitRules.All);
            Enabled = true;
            return true;
        }
        catch (Exception ex)
        {
            Enabled = false;
            try
            {
                _harmony.UnpatchAll(HarmonyId);
            }
            catch (Exception rollback)
            {
                Log.Info($"[PlayFast] ERROR: patch rollback failed; all patch callbacks remain " +
                         $"disabled by their runtime guards: {rollback}");
            }
#if !PUBLIC_BUILD
            Log.Error($"[PlayFast] STRICT (dev) build: Harmony setup failed: {ex}");
            throw new InvalidOperationException("[PlayFast] STRICT (dev) build: Harmony setup failed — fix before release.", ex);
#else
            LogDisabled($"Harmony setup failed: {ex}");
            return false;
#endif
        }
    }

    internal static void Disable(string location, Exception ex)
    {
#if !PUBLIC_BUILD
        Log.Error($"[PlayFast] STRICT (dev) build failure in {location}: {ex}");
        ExceptionDispatchInfo.Capture(ex).Throw();
#else
        if (!Enabled)
            return;
        Enabled = false;
        Action? handlers = Disabled;
        if (handlers != null)
        {
            foreach (Action cleanup in handlers.GetInvocationList())
            {
                try { cleanup(); }
                catch (Exception cleanupError)
                {
                    Log.Info($"[PlayFast] WARNING: disable cleanup failed: {cleanupError}");
                }
            }
        }
        LogDisabled($"{location} failed: {ex}");
#endif
    }

    private static void LogDisabled(string reason) =>
        Log.Info($"[PlayFast] DISABLED — {reason}. The game will continue with its vanilla pacing.");
}

/// <summary>
/// Preflight catalog for every non-public or string-named game member Play Fast relies on.
/// Keep this list synchronized with scripts/verify-hooks.sh (the PlayFast section).
/// </summary>
internal static class HookCatalog
{
    internal static IReadOnlyList<string> FindMissing()
    {
        var missing = new List<string>();

        // Async wait rules (validates each method, [AsyncStateMachine], MoveNext, and exact Cmd call counts)
        missing.AddRange(AsyncWaitPatcher.FindMissing(WaitRules.All));

        // Direct Tween & Transition hooks
        Method(typeof(TweenHelper), "AwaitFinished", missing,
            new[] { typeof(Godot.Tween), typeof(Godot.Node), typeof(CancellationToken) });
        Method(typeof(CardPileCmd), "AppendPileLerpTween", missing,
            new[] { typeof(Godot.Tween), typeof(NCard), typeof(PileType), typeof(PileType?) });
        Method(typeof(CardCmd), "PreviewInternal", missing);
        Method(typeof(Cmd), "Wait", missing, new[] { typeof(float), typeof(bool) });

        Method(typeof(NPlayerHand), "AnimIn", missing, Type.EmptyTypes);
        Method(typeof(NPlayerHand), "AnimOut", missing, Type.EmptyTypes);
        Field(typeof(NPlayerHand), "_animInTween", missing);
        Field(typeof(NPlayerHand), "_animOutTween", missing);

        Method(typeof(NCreature), "PerformIntent", missing, Type.EmptyTypes);
        Method(typeof(NCreature), "RevealIntents", missing, Type.EmptyTypes);
        Field(typeof(NCreature), "_intentFadeTween", missing);

        Method(typeof(NCreatureStateDisplay), "AnimateIn", missing, new[] { typeof(HealthBarAnimMode) });
        Method(typeof(NCreatureStateDisplay), "AnimateInSimple", missing, Type.EmptyTypes);
        Method(typeof(NCreatureStateDisplay), "AnimateOutSimple", missing, Type.EmptyTypes);
        Field(typeof(NCreatureStateDisplay), "_showHideTween", missing);

        Method(typeof(NEnergyCounter), "AnimIn", missing, Type.EmptyTypes);
        Field(typeof(NEnergyCounter), "_animInTween", missing);
        Method(typeof(NCombatCardPile), "AnimIn", missing, Type.EmptyTypes);
        Field(typeof(NCombatCardPile), "_positionTween", missing);
        Method(typeof(NEndTurnButton), "AnimIn", missing, Type.EmptyTypes);
        Field(typeof(NEndTurnButton), "_positionTween", missing);
        Method(typeof(NPower), "_Ready", missing, Type.EmptyTypes);
        Field(typeof(NPower), "_animInTween", missing);

        Method(typeof(NGameOverScreen), "AnimateInQuote", missing, Type.EmptyTypes);
        Method(typeof(NGameOverScreen), "OnMainMenuButtonPressed", missing);
        Field(typeof(NGameOverScreen), "_quoteTween", missing);

        Method(typeof(NMainMenu), "OpenTimelineFromGameOverScreen", missing, Type.EmptyTypes);
        Property(typeof(NMainMenu), "SubmenuStack", missing);

        Field(typeof(NEpochInspectScreen), "_textTween", missing);
        Field(typeof(NEpochInspectScreen), "_buttonTween", missing);

        Method(typeof(NGame), "LaunchMainMenu", missing, new[] { typeof(bool) });
        Method(typeof(NTransition), "FadeOut", missing,
            new[] { typeof(float), typeof(string), typeof(CancellationToken?) });
        Method(typeof(NTransition), "FadeIn", missing,
            new[] { typeof(float), typeof(string), typeof(CancellationToken?) });

        Method(typeof(NRewardsScreen), "AfterOverlayShown", missing, Type.EmptyTypes);
        Field(typeof(NRewardsScreen), "_fadeTween", missing);

        Method(typeof(NEventLayout), "AnimateIn", missing, Type.EmptyTypes);
        Field(typeof(NEventLayout), "_descriptionTween", missing);
        Method(typeof(NAncientEventLayout), "AnimateIn", missing, Type.EmptyTypes);

        Method(typeof(NEventOptionButton), "AnimateIn", missing, Type.EmptyTypes);
        Field(typeof(NEventOptionButton), "_animInTween", missing);

        Method(typeof(NMerchantInventory), "Close", missing, Type.EmptyTypes);
        Field(typeof(NMerchantInventory), "_inventoryTween", missing);

        Method(typeof(NTreasureRoom), "EnableSkipAfterDelay", missing,
            new[] { typeof(float), typeof(CancellationToken) });

        // Native Settings -> General UI injection
        Method(typeof(NSettingsScreen), "_Ready", missing);
        Method(typeof(NSettingsPanel), "RefreshSize", missing, Type.EmptyTypes);
        Method(typeof(NSettingsPanel), "UpdateNavigation", missing, Type.EmptyTypes);
        PropertySetter(typeof(HoverTip), "Title", missing);
        PropertySetter(typeof(HoverTip), "Description", missing);
        Property(typeof(NControllerManager), "IsUsingDirectionalNavigation", missing);

        return missing;
    }

    private static FieldInfo? Field(Type type, string name, List<string> missing)
    {
        FieldInfo? value = AccessTools.Field(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}");
        return value;
    }

    private static MethodInfo? Method(Type type, string name, List<string> missing, Type[]? args = null)
    {
        MethodInfo? value = args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args);
        if (value == null) missing.Add($"{type.Name}.{name}()");
        return value;
    }

    private static PropertyInfo? Property(Type type, string name, List<string> missing)
    {
        PropertyInfo? value = AccessTools.Property(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}");
        return value;
    }

    private static MethodInfo? PropertySetter(Type type, string name, List<string> missing)
    {
        MethodInfo? value = AccessTools.PropertySetter(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}.set");
        return value;
    }
}

/// <summary>
/// Preflight for the game members Play Fast's compiled code names directly (public calls, fields,
/// types). Resolving every member token in our IL against the loaded game catches renames at
/// startup instead of mid-run.
/// </summary>
internal static class CompiledReferences
{
    private static readonly OpCode[] OneByteOpCodes = new OpCode[256];
    private static readonly OpCode[] TwoByteOpCodes = new OpCode[256];

    static CompiledReferences()
    {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var opCode = (OpCode)field.GetValue(null)!;
            ushort value = unchecked((ushort)opCode.Value);
            if (opCode.Size == 1)
                OneByteOpCodes[value] = opCode;
            else
                TwoByteOpCodes[value & 0xFF] = opCode;
        }
    }

    internal static IReadOnlyList<string> FindUnresolved(Assembly assembly)
    {
        var unresolved = new List<string>();
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            foreach (Exception? loaderError in ex.LoaderExceptions)
                if (loaderError != null) unresolved.Add(loaderError.Message);
            return unresolved;
        }

        const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                                      | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (Type type in types)
        {
            Type[]? typeArgs = type.IsGenericType ? type.GetGenericArguments() : null;
            foreach (MethodBase method in type.GetMethods(declared).Concat<MethodBase>(type.GetConstructors(declared)))
            {
                byte[]? il = method.GetMethodBody()?.GetILAsByteArray();
                if (il == null)
                    continue;
                Type[]? methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
                for (int i = 0; i < il.Length;)
                {
                    OpCode op = il[i] == 0xFE ? TwoByteOpCodes[il[i + 1]] : OneByteOpCodes[il[i]];
                    if (op.Size == 0)
                        throw new InvalidOperationException($"unknown IL opcode 0x{il[i]:X2} at {i} in {type.Name}.{method.Name}");
                    i += op.Size;
                    switch (op.OperandType)
                    {
                        case OperandType.InlineMethod:
                        case OperandType.InlineField:
                        case OperandType.InlineType:
                        case OperandType.InlineTok:
                            try
                            {
                                method.Module.ResolveMember(BitConverter.ToInt32(il, i), typeArgs, methodArgs);
                            }
                            catch (Exception ex) when (ex is MissingMemberException or TypeLoadException)
                            {
                                unresolved.Add($"{type.Name}.{method.Name}: {ex.Message}");
                            }
                            i += 4;
                            break;
                        case OperandType.InlineNone:
                            break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar:
                            i += 1;
                            break;
                        case OperandType.InlineVar:
                            i += 2;
                            break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR:
                            i += 8;
                            break;
                        case OperandType.InlineSwitch:
                            i += 4 + 4 * BitConverter.ToInt32(il, i);
                            break;
                        default:
                            i += 4;
                            break;
                    }
                }
            }
        }
        return unresolved;
    }
}

internal static class Reflect
{
    internal static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    internal static MethodInfo Method(Type type, string name, Type[]? args = null) =>
        (args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args))
        ?? throw new MissingMethodException(type.FullName, name);

    internal static MethodInfo PropertyGetter(Type type, string name) =>
        AccessTools.PropertyGetter(type, name) ?? throw new MissingMemberException(type.FullName, name);

    internal static MethodInfo PropertySetter(Type type, string name) =>
        AccessTools.PropertySetter(type, name) ?? throw new MissingMemberException(type.FullName, name);
}
