using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;

namespace TrainMode.Guides;

/// <summary>
/// Manages the singleton floating monster behavior graph during live combat (hover over any
/// enemy NCreature -> show visual behavior state machine + NOW state) and provides shared helpers
/// so Staging/What-If/Refight monster portraits can display the same graph on hover.
/// </summary>
internal static class CombatMonsterHoverHost
{
    private static bool _initialized;
    private static NMonsterBehaviorGraph? _combatGraph;
    private static NMonsterBehaviorGraph? _overlayGraph;
    private static NCreature? _focusedCreature;

    internal static void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        ModRuntime.Disabled += HideAll;
        TrainModeConfig.Changed += OnConfigChanged;
        ActiveScreenContext.Instance.Updated += OnScreenContextUpdated;
    }

    internal static void AttachPortraitHover(
        Control portraitFrame,
        Func<IReadOnlyList<MonsterGuide>> monstersProvider,
        Control overlayHost,
        IRunState? runState)
    {
        if (!GodotObject.IsInstanceValid(portraitFrame) || !GodotObject.IsInstanceValid(overlayHost))
            return;

        portraitFrame.MouseFilter = Control.MouseFilterEnum.Stop;
        portraitFrame.Connect(Control.SignalName.MouseEntered, Callable.From(() =>
        {
            if (!ModRuntime.Enabled || !TrainModeConfig.MonsterHoverGraphEnabled)
                return;
            IReadOnlyList<MonsterGuide> guides = monstersProvider();
            if (guides.Count == 0)
                return;
            MonsterGuide target = guides[0];
            ShowOnOverlay(overlayHost, portraitFrame, target);
        }));
        portraitFrame.Connect(Control.SignalName.MouseExited, Callable.From(() =>
        {
            HideOverlayFor(portraitFrame);
        }));
        portraitFrame.Connect(Node.SignalName.TreeExiting, Callable.From(() =>
        {
            HideOverlayFor(portraitFrame);
        }));
    }

    internal static void ShowOnOverlay(
        Control overlayHost,
        Control anchorControl,
        MonsterGuide guide,
        string? currentStateId = null,
        int? liveHp = null,
        int? liveMaxHp = null)
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.MonsterHoverGraphEnabled)
            return;
        if (!GodotObject.IsInstanceValid(overlayHost) || !GodotObject.IsInstanceValid(anchorControl))
            return;

        if (_overlayGraph == null || !GodotObject.IsInstanceValid(_overlayGraph) || _overlayGraph.GetParent() != overlayHost)
        {
            if (_overlayGraph != null && GodotObject.IsInstanceValid(_overlayGraph))
            {
                _overlayGraph.GetParent()?.RemoveChild(_overlayGraph);
                _overlayGraph.QueueFree();
            }
            _overlayGraph = new NMonsterBehaviorGraph { ZIndex = 40 };
            overlayHost.AddChild(_overlayGraph);
        }

        _overlayGraph.ShowForGuide(anchorControl, guide, anchorControl, currentStateId, liveHp, liveMaxHp);
    }

    internal static void HideOverlayFor(object ownerTag)
    {
        if (_overlayGraph != null && GodotObject.IsInstanceValid(_overlayGraph))
            _overlayGraph.HideIfOwner(ownerTag);
    }

    internal static void HideAll()
    {
        _focusedCreature = null;
        if (_combatGraph != null && GodotObject.IsInstanceValid(_combatGraph))
            _combatGraph.HideGraph();
        if (_overlayGraph != null && GodotObject.IsInstanceValid(_overlayGraph))
            _overlayGraph.HideGraph();
    }

    internal static void OnCreatureFocused(NCreature creatureNode)
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.MonsterHoverGraphEnabled)
            return;
        if (!GodotObject.IsInstanceValid(creatureNode) || !creatureNode.IsFocused)
            return;

        Creature entity = creatureNode.Entity;
        if (entity == null || !entity.IsEnemy || !entity.IsAlive || entity.Monster == null)
            return;
        if (NTargetManager.Instance?.IsInSelection == true)
            return;
        NCombatRoom? combatRoom = NCombatRoom.Instance;
        if (combatRoom == null || combatRoom.Ui.Hand.InCardPlay)
            return;
        if (ActiveScreenContext.Instance?.GetCurrentScreen() != combatRoom)
            return;

        NGlobalUi? globalUi = NRun.Instance?.GlobalUi;
        if (globalUi == null || !GodotObject.IsInstanceValid(globalUi))
            return;

        if (_combatGraph == null || !GodotObject.IsInstanceValid(_combatGraph) || _combatGraph.GetParent() != globalUi)
        {
            if (_combatGraph != null && GodotObject.IsInstanceValid(_combatGraph))
            {
                _combatGraph.GetParent()?.RemoveChild(_combatGraph);
                _combatGraph.QueueFree();
            }
            _combatGraph = new NMonsterBehaviorGraph { ZIndex = 90 };
            globalUi.AddChild(_combatGraph);
        }

        IRunState? runState = RunManager.Instance?.DebugOnlyGetState();
        EncounterModel? encounter = (runState?.CurrentRoom as CombatRoom)?.Encounter;
        MonsterModel monster = entity.Monster;
        MonsterGuide guide = GuideResolver.BuildSingleMonsterGuide(
            monster,
            runState,
            encounter,
            liveStateMachine: monster.MoveStateMachine);

        string? currentStateId = monster.NextMove?.StateId;
        var powerTags = new List<string>();
        foreach (PowerModel p in entity.Powers)
        {
            string title = GuideResolver.SafeLocText(p.Title, p.Id.Entry);
            if (!string.IsNullOrEmpty(title))
                powerTags.Add(p.Amount > 1 ? $"{title} {p.Amount}" : title);
        }

        _focusedCreature = creatureNode;
        Control anchor = creatureNode.Hitbox != null && GodotObject.IsInstanceValid(creatureNode.Hitbox)
            ? creatureNode.Hitbox
            : creatureNode;
        _combatGraph.ShowForGuide(
            anchor,
            guide,
            creatureNode,
            currentStateId,
            entity.CurrentHp,
            entity.MaxHp,
            powerTags);
    }

    internal static void OnCreatureUnfocusedOrTargeting(NCreature creatureNode)
    {
        if (ReferenceEquals(_focusedCreature, creatureNode))
            _focusedCreature = null;
        if (_combatGraph != null && GodotObject.IsInstanceValid(_combatGraph))
            _combatGraph.HideIfOwner(creatureNode);
    }

    private static void OnConfigChanged()
    {
        if (!TrainModeConfig.MonsterHoverGraphEnabled)
            HideAll();
    }

    private static void OnScreenContextUpdated()
    {
        if (!ModRuntime.Enabled)
        {
            HideAll();
            return;
        }

        IScreenContext? current = ActiveScreenContext.Instance?.GetCurrentScreen();
        if (current is not NCombatRoom && _combatGraph != null && GodotObject.IsInstanceValid(_combatGraph))
        {
            _focusedCreature = null;
            _combatGraph.HideGraph();
        }
    }
}

[HarmonyPatch(typeof(NCreature), "OnFocus")]
internal static class NCreature_OnFocus_BehaviorGraphPatch
{
    private static void Postfix(NCreature __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { CombatMonsterHoverHost.OnCreatureFocused(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreature_OnFocus_BehaviorGraphPatch), ex); }
    }
}

[HarmonyPatch(typeof(NCreature), "OnUnfocus")]
internal static class NCreature_OnUnfocus_BehaviorGraphPatch
{
    private static void Postfix(NCreature __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { CombatMonsterHoverHost.OnCreatureUnfocusedOrTargeting(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreature_OnUnfocus_BehaviorGraphPatch), ex); }
    }
}

[HarmonyPatch(typeof(NCreature), "OnTargetingStarted")]
internal static class NCreature_OnTargetingStarted_BehaviorGraphPatch
{
    private static void Postfix(NCreature __instance)
    {
        if (!ModRuntime.Enabled) return;
        try { CombatMonsterHoverHost.OnCreatureUnfocusedOrTargeting(__instance); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreature_OnTargetingStarted_BehaviorGraphPatch), ex); }
    }
}
