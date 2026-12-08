using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Achievements;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace TrainMode;

/// <summary>
/// Owns Training Mode's all-or-nothing Harmony lifecycle. A game update that moves a hook or
/// changes an expected signature leaves the unmodified game running and records every missing
/// member in the log. Independent copy from FlatMap, DeckView, and Play Fast.
/// </summary>
internal static class ModRuntime
{
    internal const string HarmonyId = "ernes.trainmode";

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
            Log.Error($"[TrainingMode] STRICT (dev) build: compatibility preflight threw: {ex}");
            throw new InvalidOperationException("[TrainingMode] STRICT (dev) build: compatibility preflight threw — fix HookCatalog or CompiledReferences.", ex);
#else
            LogDisabled($"compatibility preflight failed: {ex}");
            return false;
#endif
        }
        if (missing.Count > 0)
        {
            string list = string.Join(", ", missing);
#if !PUBLIC_BUILD
            Log.Error($"[TrainingMode] STRICT (dev) build: preflight found missing hooks: {list}");
            throw new InvalidOperationException($"[TrainingMode] STRICT (dev) build: preflight found missing hooks: {list}");
#else
            LogDisabled("incompatible game build; missing hooks: " + list);
            return false;
#endif
        }

        _harmony = new Harmony(HarmonyId);
        try
        {
            _harmony.PatchAll(assembly);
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
                Log.Info($"[TrainingMode] ERROR: patch rollback failed; all patch callbacks remain " +
                         $"disabled by their runtime guards: {rollback}");
            }
#if !PUBLIC_BUILD
            Log.Error($"[TrainingMode] STRICT (dev) build: Harmony setup failed: {ex}");
            throw new InvalidOperationException("[TrainingMode] STRICT (dev) build: Harmony setup failed — fix before release.", ex);
#else
            LogDisabled($"Harmony setup failed: {ex}");
            return false;
#endif
        }
    }

    internal static void Disable(string location, Exception ex)
    {
#if !PUBLIC_BUILD
        Log.Error($"[TrainingMode] STRICT (dev) build failure in {location}: {ex}");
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
                    Log.Info($"[TrainingMode] WARNING: disable cleanup failed: {cleanupError}");
                }
            }
        }
        LogDisabled($"{location} failed: {ex}");
#endif
    }

    private static void LogDisabled(string reason) =>
        Log.Info($"[TrainingMode] DISABLED — {reason}. The game will continue with its vanilla behavior.");
}

/// <summary>
/// Preflight catalog for every non-public or string-named game member Training Mode relies on.
/// Keep this list synchronized with scripts/verify-hooks.sh.
/// </summary>
internal static class HookCatalog
{
    internal static IReadOnlyList<string> FindMissing()
    {
        var missing = new List<string>();

        // Native Settings -> General UI injection
        Method(typeof(NSettingsScreen), "_Ready", missing);
        Method(typeof(NSettingsPanel), "RefreshSize", missing, Type.EmptyTypes);
        Method(typeof(NSettingsPanel), "UpdateNavigation", missing, Type.EmptyTypes);
        PropertySetter(typeof(HoverTip), "Title", missing);
        PropertySetter(typeof(HoverTip), "Description", missing);
        Property(typeof(NControllerManager), "IsUsingDirectionalNavigation", missing);

        // GuideResolver monster move state machine inspection
        Method(typeof(MonsterModel), "GenerateMoveStateMachine", missing, Type.EmptyTypes);
        Field(typeof(MonsterMoveStateMachine), "_initialState", missing);
        PropertyGetter(typeof(ConditionalBranchState), "States", missing);
        Type? condBranchType = typeof(ConditionalBranchState).GetNestedType("ConditionalBranch", BindingFlags.NonPublic);
        if (condBranchType == null)
            missing.Add("ConditionalBranchState+ConditionalBranch");
        else
            Field(condBranchType, "id", missing);

        // SandboxSanitizer & RunContextSwapper reflection targets
        Field(typeof(RunState), "<Rng>k__BackingField", missing);
        Field(typeof(Player), "<PlayerRng>k__BackingField", missing);
        Field(typeof(Player), "<PlayerOdds>k__BackingField", missing);
        Field(typeof(RelicGrabBag), "_deques", missing);
        Field(typeof(ActModel), "_rooms", missing);
        Field(typeof(NSceneContainer), "_currentScene", missing);
        Field(typeof(ActiveScreenContext), "Updated", missing);

        Field(typeof(RunManager), "<State>k__BackingField", missing);
        Method(typeof(RunManager), "InitializeShared", missing, new[]
        {
            typeof(INetGameService), typeof(PeerInputSynchronizer), typeof(bool),
            typeof(DateTimeOffset?), typeof(long), typeof(long), typeof(long), typeof(int)
        });
        Method(typeof(RunManager), "InitializeRunLobby", missing);

        Field(typeof(CombatManager), "<StateTracker>k__BackingField", missing);
        Field(typeof(CombatManager), "<History>k__BackingField", missing);
        Field(typeof(CombatManager), "_turnState", missing);
        Field(typeof(CombatManager), "_turnLoopTask", missing);
        Field(typeof(CombatManager), "_cardOrPotionEffectDepth", missing);
        Field(typeof(CombatManager), "_playerActionsDisabled", missing);
        Field(typeof(CombatManager), "<IsPaused>k__BackingField", missing);
        Field(typeof(CombatManager), "CombatSetUp", missing);
        Field(typeof(CombatManager), "CombatBegan", missing);
        Field(typeof(CombatManager), "CombatEnded", missing);
        Field(typeof(CombatManager), "CombatWon", missing);
        Field(typeof(CombatManager), "CreaturesChanged", missing);
        Field(typeof(CombatManager), "TurnStarted", missing);
        Field(typeof(CombatManager), "TurnEnded", missing);
        Field(typeof(CombatManager), "PlayerEndedTurn", missing);
        Field(typeof(CombatManager), "PlayerUnendedTurn", missing);
        Field(typeof(CombatManager), "AboutToSwitchToEnemyTurn", missing);
        Field(typeof(CombatManager), "PlayerActionsDisabledChanged", missing);

        // SandboxGuards patches
        Method(typeof(SaveManager), "SaveRun", missing);
        Method(typeof(SaveManager), "SaveProgressFile", missing);
        Method(typeof(SaveManager), "UpdateProgressAfterCombatWon", missing);
        Method(typeof(SaveManager), "DeleteCurrentRun", missing);
        Method(typeof(SaveManager), "SaveRunHistory", missing);
        Method(typeof(AchievementsHelper), "CheckForDefeatedAllEnemiesAchievement", missing);
        Method(typeof(AchievementsHelper), "AfterBossDefeated", missing);
        Method(typeof(RunManager), "WriteReplay", missing);
        Method(typeof(RunManager), "OnEnded", missing);
        Method(typeof(RunManager), "Proceed", missing);
        Method(typeof(RunManager), "ProceedFromTerminalRewardsScreen", missing);
        Method(typeof(RunManager), "ProceedFromTerminalRewardsScreenAsync", missing);
        Method(typeof(Hook), "AfterCombatEnd", missing);
        Method(typeof(NCombatUi), "OnCombatWon", missing);
        Method(typeof(CombatRoom), "OfferRoomEndRewards", missing);
        Method(typeof(NRun), "ShowGameOverScreen", missing);
        Method(typeof(CombatManager), "LoseCombat", missing);
        Method(typeof(NMapScreen), "Open", missing);

        // StagingPatches
        Method(typeof(RunManager), "EnterRoomInternal", missing, new[] { typeof(AbstractRoom), typeof(bool) });

        // PublicPoolReader & WhatIfPatches
        PropertyGetter(typeof(ActModel), "NumberOfWeakEncounters", missing);
        Field(typeof(NCardRewardSelectionScreen), "_options", missing);
        Method(typeof(NCardRewardSelectionScreen), "_Ready", missing);
        Field(typeof(NRewardsScreen), "_rewardsSet", missing);
        Method(typeof(NRewardsScreen), "_Ready", missing);
        Method(typeof(NMerchantInventory), "_Ready", missing);
        Method(typeof(NRestSiteRoom), "_Ready", missing);
        Field(typeof(NEventRoom), "_event", missing);
        Method(typeof(NEventRoom), "_Ready", missing);

        // MapPredictor
        Field(typeof(NMapPoint), "_runState", missing);
        Method(typeof(NMapScreen), "_Ready", missing);
        Method(typeof(NMapScreen), "Close", missing);
        Method(typeof(NMapPoint), "ConnectSignals", missing);
        Method(typeof(NMapPoint), "OnFocus", missing);
        Method(typeof(NMapPoint), "OnUnfocus", missing);

        return missing;
    }

    internal static FieldInfo? Field(Type type, string name, List<string> missing)
    {
        FieldInfo? value = AccessTools.Field(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}");
        return value;
    }

    internal static MethodInfo? Method(Type type, string name, List<string> missing, Type[]? args = null)
    {
        MethodInfo? value = args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args);
        if (value == null) missing.Add($"{type.Name}.{name}()");
        return value;
    }

    internal static PropertyInfo? Property(Type type, string name, List<string> missing)
    {
        PropertyInfo? value = AccessTools.Property(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}");
        return value;
    }

    internal static MethodInfo? PropertyGetter(Type type, string name, List<string> missing)
    {
        MethodInfo? value = AccessTools.PropertyGetter(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}.get");
        return value;
    }

    internal static MethodInfo? PropertySetter(Type type, string name, List<string> missing)
    {
        MethodInfo? value = AccessTools.PropertySetter(type, name);
        if (value == null) missing.Add($"{type.Name}.{name}.set");
        return value;
    }
}

/// <summary>
/// Preflight for the game members Training Mode's compiled code names directly.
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
