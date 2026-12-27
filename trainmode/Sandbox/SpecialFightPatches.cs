using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using TrainMode.Core;

namespace TrainMode.Sandbox;

internal sealed record MultiEncounterSlotEntry(
    string AssignedSlotName,
    string? OriginalSlotName);

internal sealed record MultiEncounterGroup(
    EncounterModel CanonicalComponent,
    IReadOnlyList<MultiEncounterSlotEntry> Members,
    IReadOnlyList<string> ExtraSummonSlots);

/// <summary>
/// Tracks active special-fight modifiers (enemy HP multiplier and/or multi-elite composition)
/// strictly for the lifetime of one sandbox trial. Always cleared on sandbox teardown.
/// </summary>
internal static class SpecialFightSession
{
    private static readonly MethodInfo EncounterScenePathGetter =
        Reflect.PropertyGetter(typeof(EncounterModel), "ScenePath");

    internal static decimal ActiveEnemyHpMultiplier { get; private set; } = 1m;
    internal static EncounterModel? ActiveEncounter { get; private set; }
    internal static bool IsRealCombatWeight { get; private set; }
    internal static IReadOnlyList<MultiEncounterGroup> ActiveMultiEncounterGroups { get; private set; } =
        Array.Empty<MultiEncounterGroup>();
    internal static IReadOnlyList<string> SlotNames { get; private set; } = Array.Empty<string>();
    internal static float LayoutScale { get; set; } = 1f;
    internal static ICombatState? ScaledCombat { get; private set; }

    internal static bool IsActiveContext =>
        SandboxSession.IsCurrent || (IsRealCombatWeight && !SandboxSession.BlockPersistence);

    internal static bool Owns(EncounterModel? encounter) =>
        IsActiveContext && encounter != null && ReferenceEquals(encounter, ActiveEncounter);

    internal static bool IsActiveMultiEncounter(EncounterModel? encounter) =>
        SandboxSession.IsCurrent && Owns(encounter) && ActiveMultiEncounterGroups.Count > 1;

    internal static void Activate(
        decimal hpMultiplier,
        EncounterModel? hostEncounter,
        IReadOnlyList<MultiEncounterGroup>? groups)
    {
        IsRealCombatWeight = false;
        ScaledCombat = null;
        ActiveEnemyHpMultiplier = hpMultiplier;
        ActiveEncounter = hostEncounter;
        ActiveMultiEncounterGroups = groups ?? Array.Empty<MultiEncounterGroup>();
        SlotNames = ActiveMultiEncounterGroups.SelectMany(g =>
            g.Members.Select(m => m.AssignedSlotName).Concat(g.ExtraSummonSlots)).ToArray();
    }

    internal static void ActivateForRealCombat(decimal hpMultiplier, EncounterModel hostEncounter)
    {
        if (SandboxSession.IsInSandbox || hpMultiplier <= 1m)
        {
            ClearRealCombat();
            return;
        }
        IsRealCombatWeight = true;
        ScaledCombat = null;
        ActiveEnemyHpMultiplier = hpMultiplier;
        ActiveEncounter = hostEncounter;
        ActiveMultiEncounterGroups = Array.Empty<MultiEncounterGroup>();
        SlotNames = Array.Empty<string>();
    }

    internal static void ClearRealCombat()
    {
        if (!IsRealCombatWeight)
            return;
        Clear();
    }

    internal static void Clear()
    {
        LayoutScale = 1f;
        ScaledCombat = null;
        IsRealCombatWeight = false;
        ActiveEnemyHpMultiplier = 1m;
        ActiveEncounter = null;
        ActiveMultiEncounterGroups = Array.Empty<MultiEncounterGroup>();
        SlotNames = Array.Empty<string>();
    }

    internal static void ScaleStartingEnemies(ICombatState combat)
    {
        if (ScaledCombat != null)
            throw new InvalidOperationException("Practice combat was initialized twice.");
        ScaledCombat = combat;
        foreach (Creature enemy in combat.Enemies)
        {
            ScaleEnemy(enemy);
            // Reattach restores a fixed HP pool. Ordinary heals and damage caps stay vanilla.
            if (enemy.GetPower<ReattachPower>() is { } revive)
                revive.SetAmount(SpecialFightLogic.ScaleHp(revive.Amount, ActiveEnemyHpMultiplier), silent: true);
        }
    }

    internal static void ScaleEnemy(Creature enemy)
    {
        int current = enemy.CurrentHp;
        enemy.SetMaxHpInternal(SpecialFightLogic.ScaleHp(enemy.MaxHp, ActiveEnemyHpMultiplier));
        enemy.SetCurrentHpInternal(SpecialFightLogic.ScaleHp(current, ActiveEnemyHpMultiplier));
    }

    internal static string GetEncounterScenePath(EncounterModel encounter) =>
        (string)EncounterScenePathGetter.Invoke(encounter, null)!;

    internal static float ComputeTargetCameraScaling()
    {
        float minScale = ActiveMultiEncounterGroups.Count >= 3 ? 0.80f : 0.85f;
        foreach (MultiEncounterGroup g in ActiveMultiEncounterGroups)
            minScale = Math.Min(minScale, g.CanonicalComponent.GetCameraScaling());
        return minScale;
    }

    internal static Vector2 ComputeTargetCameraOffset()
    {
        float maxDownY = 40f;
        foreach (MultiEncounterGroup g in ActiveMultiEncounterGroups)
            maxDownY = Math.Max(maxDownY, g.CanonicalComponent.GetCameraOffset().Y);
        return Vector2.Down * maxDownY;
    }

    internal static Control CreateSyntheticEncounterSlots()
    {
        var root = new Control
        {
            Name = "TrainModeMultiEliteSlots",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        foreach (string slot in SlotNames)
            root.AddChild(new Marker2D { Name = slot });
        return root;
    }
}

// At this point all vanilla unique HP rolls and AfterAddedToRoom adjustments are
// complete, but no opening relics or damage effects have resolved.
[HarmonyPatch(typeof(Hook), "BeforeCombatStart")]
internal static class Hook_BeforeCombatStart_SpecialFightPatch
{
    private static void Prefix(ICombatState? combatState)
    {
        if (SpecialFightSession.ActiveEnemyHpMultiplier > 1m && combatState != null &&
            SpecialFightSession.Owns(combatState.Encounter))
            SpecialFightSession.ScaleStartingEnemies(combatState);
    }
}

[HarmonyPatch(typeof(CombatState), "CreateCreature")]
internal static class CombatState_CreateCreature_SpecialFightPatch
{
    private static void Postfix(CombatState __instance, Creature __result)
    {
        if (SpecialFightSession.IsActiveContext && ReferenceEquals(__instance, SpecialFightSession.ScaledCombat) &&
            __result.Side == CombatSide.Enemy)
            SpecialFightSession.ScaleEnemy(__result);
    }
}

[HarmonyPatch(typeof(Creature), "SetUniqueMonsterHpValue")]
internal static class Creature_SetUniqueMonsterHpValue_SpecialFightPatch
{
    private static void Prefix(ref IReadOnlyList<Creature> creaturesOnSide)
    {
        if (!SpecialFightSession.IsActiveContext || SpecialFightSession.ScaledCombat is not { } combat ||
            !ReferenceEquals(creaturesOnSide, combat.Enemies))
            return;

        // Summon rolls exclude peers' MaxHp in base units. Only this read-only
        // input uses detached copies, so the game still makes the sole RNG draw.
        creaturesOnSide = creaturesOnSide.Select(peer =>
        {
            var copy = new Creature(peer.Monster!.CanonicalInstance.ToMutable(), peer.Side, peer.SlotName);
            int baseHp = peer.MonsterMaxHpBeforeModification
                ?? (int)Math.Round(peer.MaxHp / SpecialFightSession.ActiveEnemyHpMultiplier, MidpointRounding.AwayFromZero);
            copy.SetMaxHpInternal(baseHp);
            return copy;
        }).ToArray();
    }
}

[HarmonyPatch(typeof(Creature), "ScaleHpForMultiplayer")]
internal static class Creature_ScaleHpForMultiplayer_SpecialFightPatch
{
    private static void Postfix(EncounterModel? encounter, int playerCount, ref decimal __result)
    {
        // Later HP pools (Test Subject forms, Tough Egg hatch) use this helper.
        if (SpecialFightSession.ScaledCombat != null && playerCount == 1 && SpecialFightSession.Owns(encounter))
            __result = SpecialFightLogic.ScaleHp((int)__result, SpecialFightSession.ActiveEnemyHpMultiplier);
    }
}

// Vanilla resolves the global music controller after a delay, when a cancelled
// simulation may already have returned to a different room or the main menu.
[HarmonyPatch(typeof(InfestedPower), "RevealWrigglersAfterDeathAnim")]
internal static class InfestedPower_RevealWrigglersAfterDeathAnim_SpecialFightPatch
{
    private static bool Prefix(List<Creature> wrigglers, float deathAnimLength, ref Task __result)
    {
        if (!SandboxSession.BlockPersistence)
            return true;
        __result = RevealAsync(wrigglers, deathAnimLength);
        return false;
    }

    private static async Task RevealAsync(List<Creature> wrigglers, float delay)
    {
        if (wrigglers.Count == 0)
            return;
        ICombatState? combat = wrigglers[0].CombatState;
        if (!SandboxSession.IsCurrent || combat == null)
            return;
        await Cmd.CustomScaledWait(delay, delay);
        if (!SandboxSession.IsCurrent || !ReferenceEquals(combat.RunState, RunManager.Instance.DebugOnlyGetState()) ||
            !ReferenceEquals(combat, (combat.RunState.CurrentRoom as CombatRoom)?.CombatState))
            return;
        if (TestMode.IsOff)
            NRunMusicController.Instance?.TriggerEliteSecondPhase();
        foreach (Creature wriggler in wrigglers)
            wriggler.SetNodeVisible(visible: true);
    }
}

[HarmonyPatch(typeof(NRunMusicController), "UpdateMusicParameter")]
internal static class NRunMusicController_UpdateMusicParameter_SpecialFightPatch
{
    private static bool Prefix() => !SandboxProfile.IsDetachedCall;
}

// Guards delayed elite second-phase music triggers (e.g. BygoneEffigy) from mutating the restored run.
[HarmonyPatch(typeof(NRunMusicController), "TriggerEliteSecondPhase")]
internal static class NRunMusicController_TriggerEliteSecondPhase_SpecialFightPatch
{
    private static bool Prefix() => !SandboxProfile.IsDetachedCall;
}

[HarmonyPatch(typeof(EncounterModel), "Slots", MethodType.Getter)]
internal static class EncounterModel_Slots_SpecialFightPatch
{
    private static void Postfix(EncounterModel __instance, ref IReadOnlyList<string> __result)
    {
        if (SpecialFightSession.IsActiveMultiEncounter(__instance))
            __result = SpecialFightSession.SlotNames;
    }
}

[HarmonyPatch(typeof(EncounterModel), "HasScene", MethodType.Getter)]
internal static class EncounterModel_HasScene_SpecialFightPatch
{
    private static void Postfix(EncounterModel __instance, ref bool __result)
    {
        if (SpecialFightSession.IsActiveMultiEncounter(__instance))
            __result = true;
    }
}

[HarmonyPatch(typeof(EncounterModel), "CreateScene")]
internal static class EncounterModel_CreateScene_SpecialFightPatch
{
    private static bool Prefix(EncounterModel __instance, ref Control __result)
    {
        if (!SpecialFightSession.IsActiveMultiEncounter(__instance))
            return true;

        __result = SpecialFightSession.CreateSyntheticEncounterSlots();
        return false;
    }
}

[HarmonyPatch(typeof(EncounterModel), "GetAssetPaths")]
internal static class EncounterModel_GetAssetPaths_SpecialFightPatch
{
    private static void Postfix(EncounterModel __instance, ref IEnumerable<string> __result)
    {
        if (!SpecialFightSession.IsActiveMultiEncounter(__instance))
            return;

        var paths = new HashSet<string>(__result, StringComparer.Ordinal);
        // HasScene postfix returns true so NCombatRoom creates our synthetic EncounterSlots,
        // which causes vanilla GetAssetPaths to add ScenePath even if host has no .tscn on disk.
        if (!__instance.CanonicalInstance.HasScene)
            paths.Remove(SpecialFightSession.GetEncounterScenePath(__instance));

        foreach (MultiEncounterGroup group in SpecialFightSession.ActiveMultiEncounterGroups)
        {
            EncounterModel comp = group.CanonicalComponent;
            paths.UnionWith(comp.ExtraAssetPaths);
            if (comp.HasScene)
                paths.Add(SpecialFightSession.GetEncounterScenePath(comp));
            // MonsterModel.AssetPaths calls GenerateMoveStateMachine(), which asserts mutable on
            // monsters (e.g. TerrorEel, DecimillipedeSegment) that assign move-state properties.
            foreach (MonsterModel possible in comp.AllPossibleMonsters)
                paths.UnionWith(possible.CanonicalInstance.ToMutable().AssetPaths);
        }
        __result = paths;
    }
}

[HarmonyPatch(typeof(NCombatRoom), "CreateEnemyNodes")]
internal static class NCombatRoom_CreateEnemyNodes_SpecialFightPatch
{
    private static readonly MethodInfo EncounterSlotsGetter =
        Reflect.PropertyGetter(typeof(NCombatRoom), "EncounterSlots");

    private static void Postfix(NCombatRoom __instance, ICombatRoomVisuals ____visuals)
    {
        if (!SpecialFightSession.IsActiveMultiEncounter(____visuals.Encounter))
            return;

        Control slots = (Control?)EncounterSlotsGetter.Invoke(__instance, null)
            ?? throw new InvalidOperationException("Missing multi-elite slots.");
        var enemies = __instance.CreatureNodes.Where(n => n.Entity.IsEnemy)
            .ToDictionary(n => n.Entity.SlotName!, StringComparer.Ordinal);
        var inputs = new List<MultiEliteLayoutGroupInput>();
        foreach (MultiEncounterGroup group in SpecialFightSession.ActiveMultiEncounterGroups)
        {
            Control? template = group.CanonicalComponent.HasScene ? group.CanonicalComponent.CreateScene() : null;
            try
            {
                Vector2 Slot(string name) => template!.GetNode<Marker2D>(name).Position;
                var members = new List<MultiEliteMemberInput>();
                foreach (var member in group.Members)
                {
                    var node = enemies[member.AssignedSlotName];
                    var hitbox = node.Hitbox;
                    float radius = Math.Max(Math.Abs(hitbox.Position.X), Math.Abs(hitbox.Position.X + hitbox.Size.X));
                    float width = Math.Max(2f * radius, node.Visuals.Bounds.Size.X * node.Visuals.Scale.X);
                    Vector2 pos = member.OriginalSlotName == null ? Vector2.Zero : Slot(member.OriginalSlotName);
                    members.Add(new MultiEliteMemberInput(member.AssignedSlotName, width, pos.X, pos.Y,
                        member.OriginalSlotName != null));
                }

                var extras = group.ExtraSummonSlots.Select(name =>
                {
                    Vector2 offset = Slot(name) - Slot(group.Members[0].OriginalSlotName!);
                    return new MultiEliteExtraSlotInput(name, offset.X, offset.Y);
                }).ToArray();
                inputs.Add(new MultiEliteLayoutGroupInput(group.CanonicalComponent.Id.Entry, members, extras));
            }
            finally
            {
                template?.Free();
            }
        }

        var layout = SpecialFightLogic.ComputeMultiEliteLayout(inputs, SpecialFightSession.ComputeTargetCameraScaling());
        SpecialFightSession.LayoutScale = layout.CameraScale;
        foreach (var (slot, point) in layout.Positions)
        {
            Marker2D marker = slots.GetNode<Marker2D>(slot);
            marker.Position = new Vector2(point.X, point.Y) - slots.Position;
            if (enemies.TryGetValue(slot, out var node))
                node.GlobalPosition = marker.GlobalPosition;
        }
    }
}

// Vanilla only measures current nodes. Preserve the reserved summon space
// on narrow windows and recompute from the original fit on every resize.
[HarmonyPatch(typeof(NCombatRoom), "AdjustCreatureScaleForAspectRatio")]
internal static class NCombatRoom_AdjustCreatureScaleForAspectRatio_SpecialFightPatch
{
    private static void Prefix(NCombatRoom __instance, ICombatRoomVisuals ____visuals)
    {
        if (!SpecialFightSession.IsActiveMultiEncounter(____visuals.Encounter))
            return;
        float widthRatio = Math.Min(1f, __instance.GetViewportRect().Size.X / 1920f);
        __instance.SceneContainer.Scale = Vector2.One * (SpecialFightSession.LayoutScale * widthRatio);
    }
}

[HarmonyPatch(typeof(NCombatRoom), "_Ready")]
internal static class NCombatRoom_Ready_SpecialFightPatch
{
    private static void Postfix(NCombatRoom __instance, ICombatRoomVisuals ____visuals)
    {
        if (!SpecialFightSession.IsActiveMultiEncounter(____visuals.Encounter))
            return;

        Vector2 desiredOffset = SpecialFightSession.ComputeTargetCameraOffset();
        Vector2 vanillaOffset = ____visuals.Encounter.GetCameraOffset();

        __instance.SceneContainer.Position = __instance.SceneContainer.Position - vanillaOffset + desiredOffset;
        __instance.UpdateCreatureNavigation();
    }
}

[HarmonyPatch(typeof(ReattachPower), "DoFadeOutOnAllSegments")]
internal static class ReattachPower_DoFadeOutOnAllSegments_SpecialFightPatch
{
    private static bool Prefix(ReattachPower __instance)
    {
        // Vanilla fades out every creature in CombatState.Enemies because DecimillipedeElite has no other enemies.
        // In multi-elite sandbox fights, fade out and remove only the dead Decimillipede segments.
        if (SandboxProfile.IsDetachedCall)
            return false;
        ICombatState? combatState = __instance.CombatState;
        if (combatState == null || !SpecialFightSession.IsActiveMultiEncounter(combatState.Encounter))
            return true;

        List<Creature> segments = combatState.Enemies.Where(e => e.HasPower<ReattachPower>()).ToList();
        var segmentNodes = new List<NCreature>(segments.Count);
        foreach (Creature seg in segments)
        {
            NCreature? node = NCombatRoom.Instance?.GetCreatureNode(seg);
            if (node != null)
            {
                node.AnimHideIntent();
                segmentNodes.Add(node);
            }
        }

        if (segmentNodes.Count > 0)
        {
            NMonsterDeathVfx? vfx = NMonsterDeathVfx.Create(segmentNodes);
            if (vfx != null)
            {
                Node parent = segmentNodes[0].GetParent();
                parent.AddChildSafely(vfx);
                parent.MoveChildSafely(vfx, segmentNodes[0].GetIndex());
                Task deathTask = TaskHelper.RunSafely(PlayVfxAndRemoveNodesAsync(vfx, segmentNodes));
                foreach (NCreature node in segmentNodes)
                {
                    node.DeathAnimationTask = deathTask;
                    NCombatRoom.Instance?.RemoveCreatureNode(node);
                }
            }
        }

        if (combatState is CombatState concreteState)
        {
            foreach (Creature seg in segments)
            {
                if (seg.IsDead && concreteState.ContainsCreature(seg))
                {
                    CombatManager.Instance.RemoveCreature(seg);
                    concreteState.RemoveCreature(seg);
                }
            }
        }

        return false;
    }

    private static async Task PlayVfxAndRemoveNodesAsync(NMonsterDeathVfx vfx, List<NCreature> nodes)
    {
        await Cmd.Wait(0.25f, ignoreCombatEnd: true);
        if (!SandboxSession.IsCurrent || !GodotObject.IsInstanceValid(vfx) || !vfx.IsInsideTree())
            return;
        await vfx.PlayVfx();
        foreach (NCreature node in nodes)
            if (GodotObject.IsInstanceValid(node))
                node.QueueFreeSafely();
    }
}
