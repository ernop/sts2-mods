using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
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

    private static CombatStateTracker? _subscribedTracker;

    private static void HookCombatStateTracker()
    {
        CombatStateTracker? tracker = CombatManager.Instance?.StateTracker;
        if (ReferenceEquals(_subscribedTracker, tracker))
            return;
        UnhookCombatStateTracker();
        _subscribedTracker = tracker;
        if (tracker != null)
            tracker.CombatStateChanged += OnCombatStateChanged;
    }

    private static void UnhookCombatStateTracker()
    {
        if (_subscribedTracker != null)
            _subscribedTracker.CombatStateChanged -= OnCombatStateChanged;
        _subscribedTracker = null;
    }

    private static void OnCombatStateChanged(CombatState _)
    {
        if (!ModRuntime.Enabled || !TrainModeConfig.MonsterHoverGraphEnabled)
        {
            UnhookCombatStateTracker();
            return;
        }
        if (_focusedCreature == null ||
            !GodotObject.IsInstanceValid(_focusedCreature) ||
            !_focusedCreature.IsInsideTree() ||
            !_focusedCreature.Entity.IsAlive ||
            _combatGraph == null ||
            !GodotObject.IsInstanceValid(_combatGraph) ||
            !_combatGraph.Visible)
        {
            HideAll();
            return;
        }
        try
        {
            OnCreatureFocused(_focusedCreature);
        }
        catch (Exception ex)
        {
            UnhookCombatStateTracker();
            ModRuntime.Disable(nameof(OnCombatStateChanged), ex);
        }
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
        portraitFrame.FocusMode = Control.FocusModeEnum.All;
        bool hovered = false;
        int page = 0;

        void Show()
        {
            if (!ModRuntime.Enabled || !TrainModeConfig.MonsterHoverGraphEnabled)
                return;
            var guides = monstersProvider();
            if (guides.Count == 0)
                return;
            page %= guides.Count;
            MonsterGuide guide = guides[page];
            if (guides.Count > 1)
                guide = guide with { Name = $"{page + 1}/{guides.Count} · Wheel / ↔ · {guide.Name}" };
            ShowOnOverlay(overlayHost, portraitFrame, guide);
        }

        portraitFrame.GuiInput += input =>
        {
            int delta = input switch
            {
                InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } => 1,
                InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } => -1,
                InputEventKey { Pressed: true, Keycode: Key.Right } => 1,
                InputEventKey { Pressed: true, Keycode: Key.Left } => -1,
                _ => 0,
            };
            if (delta == 0 || !ModRuntime.Enabled || !TrainModeConfig.MonsterHoverGraphEnabled)
                return;
            int count = monstersProvider().Count;
            if (count <= 1)
                return;
            page = (page + count + delta) % count;
            portraitFrame.AcceptEvent();
            Show();
        };

        portraitFrame.MouseEntered += () =>
        {
            hovered = true;
            page = 0;
            Show();
        };
        portraitFrame.MouseExited += () =>
        {
            hovered = false;
            if (!portraitFrame.HasFocus())
                HideOverlayFor(portraitFrame);
        };
        portraitFrame.FocusEntered += Show;
        portraitFrame.FocusExited += () =>
        {
            if (!hovered)
                HideOverlayFor(portraitFrame);
        };
        portraitFrame.TreeExiting += () => HideOverlayFor(portraitFrame);
    }

    private static void EnsureOverlayGraph(Control overlayHost)
    {
        if (_overlayGraph != null && GodotObject.IsInstanceValid(_overlayGraph) && _overlayGraph.GetParent() == overlayHost)
            return;

        if (_overlayGraph != null && GodotObject.IsInstanceValid(_overlayGraph))
        {
            _overlayGraph.GetParent()?.RemoveChild(_overlayGraph);
            _overlayGraph.QueueFree();
        }
        _overlayGraph = new NMonsterBehaviorGraph { ZIndex = 40 };
        overlayHost.AddChild(_overlayGraph);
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

        EnsureOverlayGraph(overlayHost);
        if (_overlayGraph == null || !GodotObject.IsInstanceValid(_overlayGraph))
            return;

        _overlayGraph.ShowForGuide(anchorControl, guide, anchorControl, currentStateId, liveHp, liveMaxHp, isCombatHover: false);
    }

    internal static void HideOverlayFor(object ownerTag)
    {
        if (_overlayGraph != null && GodotObject.IsInstanceValid(_overlayGraph))
            _overlayGraph.HideIfOwner(ownerTag);
    }

    internal static void HideAll()
    {
        _focusedCreature = null;
        UnhookCombatStateTracker();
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
            liveStateMachine: monster.MoveStateMachine,
            liveCreature: entity);

        string? currentStateId = monster.NextMove?.StateId;
        var powerTags = new List<string>();
        foreach (PowerModel p in entity.Powers)
        {
            string title = GuideResolver.SafeLocText(p.Title, p.Id.Entry);
            if (!string.IsNullOrEmpty(title))
                powerTags.Add(p.Amount > 1 ? $"{title} {p.Amount}" : title);
        }

        _focusedCreature = creatureNode;
        HookCombatStateTracker();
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
            powerTags,
            isCombatHover: true);
    }

    internal static void OnCreatureUnfocusedOrTargeting(NCreature creatureNode)
    {
        if (ReferenceEquals(_focusedCreature, creatureNode))
        {
            _focusedCreature = null;
            UnhookCombatStateTracker();
        }
        if (_combatGraph != null && GodotObject.IsInstanceValid(_combatGraph))
            _combatGraph.HideIfOwner(creatureNode);
    }

    private static void OnConfigChanged()
    {
        if (!TrainModeConfig.MonsterHoverGraphEnabled)
        {
            _focusedCreature = null;
            UnhookCombatStateTracker();
            HideAll();
        }
    }

    private static void OnScreenContextUpdated()
    {
        if (!ModRuntime.Enabled)
        {
            _focusedCreature = null;
            UnhookCombatStateTracker();
            HideAll();
            return;
        }

        IScreenContext? current = ActiveScreenContext.Instance?.GetCurrentScreen();
        if (current is not NCombatRoom && _combatGraph != null && GodotObject.IsInstanceValid(_combatGraph))
        {
            _focusedCreature = null;
            UnhookCombatStateTracker();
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
