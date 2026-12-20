using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;

namespace TrainMode.Sandbox;

internal sealed record MultiEncounterSlotEntry(
    MonsterModel Monster,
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
    internal static EncounterModel? ActiveMultiEncounterHost { get; private set; }
    internal static IReadOnlyList<MultiEncounterGroup> ActiveMultiEncounterGroups { get; private set; } =
        Array.Empty<MultiEncounterGroup>();

    internal static bool HasActiveMultiEncounter =>
        SandboxSession.IsCurrent && ActiveMultiEncounterHost != null && ActiveMultiEncounterGroups.Count > 1;

    internal static bool IsActiveMultiEncounter(EncounterModel? encounter) =>
        HasActiveMultiEncounter && encounter != null && ReferenceEquals(encounter, ActiveMultiEncounterHost);

    internal static void Activate(
        decimal hpMultiplier,
        EncounterModel? hostEncounter,
        IReadOnlyList<MultiEncounterGroup>? groups)
    {
        ActiveEnemyHpMultiplier = hpMultiplier > 1m ? hpMultiplier : 1m;
        if (hostEncounter != null && groups is { Count: > 1 })
        {
            ActiveMultiEncounterHost = hostEncounter;
            ActiveMultiEncounterGroups = groups;
        }
        else
        {
            ActiveMultiEncounterHost = null;
            ActiveMultiEncounterGroups = Array.Empty<MultiEncounterGroup>();
        }
    }

    internal static void Clear()
    {
        ActiveEnemyHpMultiplier = 1m;
        ActiveMultiEncounterHost = null;
        ActiveMultiEncounterGroups = Array.Empty<MultiEncounterGroup>();
    }

    internal static string GetEncounterScenePath(EncounterModel encounter) =>
        (string)EncounterScenePathGetter.Invoke(encounter, null)!;

    internal static float ComputeTargetCameraScaling()
    {
        if (!HasActiveMultiEncounter)
            return 1f;
        float minScale = ActiveMultiEncounterGroups.Count >= 3 ? 0.80f : 0.85f;
        foreach (MultiEncounterGroup g in ActiveMultiEncounterGroups)
            minScale = Math.Min(minScale, g.CanonicalComponent.GetCameraScaling());
        return minScale;
    }

    internal static Vector2 ComputeTargetCameraOffset()
    {
        if (!HasActiveMultiEncounter)
            return Vector2.Zero;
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
        var added = new HashSet<string>(StringComparer.Ordinal);
        void EnsureMarker(string slotName)
        {
            if (string.IsNullOrEmpty(slotName) || !added.Add(slotName))
                return;
            root.AddChild(new Marker2D
            {
                Name = slotName,
                Position = new Vector2(1260f, 740f),
            });
        }

        foreach (MultiEncounterGroup g in ActiveMultiEncounterGroups)
        {
            foreach (MultiEncounterSlotEntry m in g.Members)
                EnsureMarker(m.AssignedSlotName);
            foreach (string extraSlot in g.ExtraSummonSlots)
                EnsureMarker(extraSlot);
        }

        return root;
    }
}

[HarmonyPatch(typeof(Creature), "ScaleMonsterHpForMultiplayer")]
internal static class Creature_ScaleMonsterHpForMultiplayer_SpecialFightPatch
{
    private static void Prefix(Creature __instance, out int __state)
    {
        __state = __instance.MaxHp;
    }

    private static void Postfix(Creature __instance, int __state)
    {
        if (!SandboxSession.IsCurrent || SpecialFightSession.ActiveEnemyHpMultiplier <= 1m)
            return;
        if (__instance.Side != CombatSide.Enemy)
            return;

        // Scale from pre-call MaxHp so a future vanilla change removing `if (playerCount != 1)`
        // before calling ScaleHpForMultiplayer can never double-scale single-player sandbox HP.
        int scaled = SpecialFightLogic.ScaleHp(__state, SpecialFightSession.ActiveEnemyHpMultiplier);
        __instance.SetMaxHpInternal(scaled);
        __instance.SetCurrentHpInternal(scaled);
    }
}

[HarmonyPatch(typeof(Creature), "ScaleHpForMultiplayer")]
internal static class Creature_ScaleHpForMultiplayer_SpecialFightPatch
{
    private static void Postfix(int playerCount, ref decimal __result)
    {
        // Keep HP-range clamp calculations (e.g. DecimillipedeSegment.AfterAddedToRoom)
        // consistent with the active singleplayer sandbox HP multiplier.
        if (!SandboxSession.IsCurrent || SpecialFightSession.ActiveEnemyHpMultiplier <= 1m || playerCount != 1)
            return;

        __result = SpecialFightLogic.ScaleHp((int)Math.Round(__result, MidpointRounding.AwayFromZero),
            SpecialFightSession.ActiveEnemyHpMultiplier);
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
            foreach (MonsterModel possible in comp.AllPossibleMonsters)
                paths.UnionWith(possible.CanonicalInstance.AssetPaths);
        }
        __result = paths;
    }
}

[HarmonyPatch(typeof(NCombatRoom), "CreateEnemyNodes")]
internal static class NCombatRoom_CreateEnemyNodes_SpecialFightPatch
{
    private static readonly MethodInfo EncounterSlotsGetter =
        Reflect.PropertyGetter(typeof(NCombatRoom), "EncounterSlots");

    private static readonly FieldInfo CreatureNodesField =
        Reflect.Field(typeof(NCombatRoom), "_creatureNodes");

    private static void Postfix(NCombatRoom __instance)
    {
        if (!SpecialFightSession.HasActiveMultiEncounter)
            return;

        Control? slotsRoot = EncounterSlotsGetter.Invoke(__instance, null) as Control;
        if (slotsRoot == null || CreatureNodesField.GetValue(__instance) is not List<NCreature> allNodes)
            return;

        var nodeByMonster = new Dictionary<MonsterModel, NCreature>();
        foreach (NCreature nc in allNodes)
        {
            if (nc.Entity?.Side == CombatSide.Enemy && nc.Entity.Monster != null)
                nodeByMonster[nc.Entity.Monster] = nc;
        }

        var groupInputs = new List<MultiEliteLayoutGroupInput>(SpecialFightSession.ActiveMultiEncounterGroups.Count);
        foreach (MultiEncounterGroup group in SpecialFightSession.ActiveMultiEncounterGroups)
        {
            Dictionary<string, Vector2> templatePositions = ReadTemplateSlotPositions(group);

            var memberInputs = new List<MultiEliteMemberInput>(group.Members.Count);
            Vector2? anchorTemplatePos = null;
            foreach (MultiEncounterSlotEntry m in group.Members)
            {
                float width = nodeByMonster.TryGetValue(m.Monster, out NCreature? nc) && nc.Visuals?.Bounds != null
                    ? nc.Visuals.Bounds.Size.X
                    : 180f;
                Vector2 tplPos = Vector2.Zero;
                bool hasTpl = m.OriginalSlotName != null && templatePositions.TryGetValue(m.OriginalSlotName, out tplPos);
                if (hasTpl && !anchorTemplatePos.HasValue)
                    anchorTemplatePos = tplPos;
                memberInputs.Add(new MultiEliteMemberInput(
                    m.AssignedSlotName,
                    width,
                    hasTpl ? tplPos.X : 0f,
                    hasTpl ? tplPos.Y : 0f,
                    hasTpl));
            }

            var extraInputs = new List<MultiEliteExtraSlotInput>(group.ExtraSummonSlots.Count);
            if (group.ExtraSummonSlots.Count > 0)
            {
                Vector2 anchorTpl = anchorTemplatePos ?? Vector2.Zero;
                for (int idx = 0; idx < group.ExtraSummonSlots.Count; idx++)
                {
                    string extraSlot = group.ExtraSummonSlots[idx];
                    Vector2 offset;
                    if (anchorTemplatePos.HasValue && templatePositions.TryGetValue(extraSlot, out Vector2 extraTpl))
                    {
                        offset = extraTpl - anchorTpl;
                    }
                    else
                    {
                        float spread = (idx - (group.ExtraSummonSlots.Count - 1) * 0.5f) * 95f;
                        float staggerY = (idx % 2 == 0) ? 10f : -26f;
                        offset = new Vector2(spread, staggerY);
                    }
                    extraInputs.Add(new MultiEliteExtraSlotInput(extraSlot, offset.X, offset.Y));
                }
            }

            groupInputs.Add(new MultiEliteLayoutGroupInput(group.CanonicalComponent.Id.Entry, memberInputs, extraInputs));
        }

        float targetScale = SpecialFightSession.ComputeTargetCameraScaling();
        Dictionary<string, LayoutPoint> layout = SpecialFightLogic.ComputeMultiEliteLayout(groupInputs, targetScale);

        foreach (MultiEncounterGroup group in SpecialFightSession.ActiveMultiEncounterGroups)
        {
            foreach (MultiEncounterSlotEntry m in group.Members)
            {
                if (!layout.TryGetValue(m.AssignedSlotName, out LayoutPoint pt))
                    continue;
                var localPos = new Vector2(pt.X, pt.Y);
                if (nodeByMonster.TryGetValue(m.Monster, out NCreature? nc))
                    nc.Position = localPos;
                Marker2D? marker = slotsRoot.GetNodeOrNull<Marker2D>(m.AssignedSlotName);
                if (marker != null)
                    marker.Position = localPos - slotsRoot.Position;
            }

            foreach (string extraSlot in group.ExtraSummonSlots)
            {
                if (!layout.TryGetValue(extraSlot, out LayoutPoint pt))
                    continue;
                Marker2D? marker = slotsRoot.GetNodeOrNull<Marker2D>(extraSlot);
                if (marker != null)
                    marker.Position = new Vector2(pt.X, pt.Y) - slotsRoot.Position;
            }
        }

        __instance.UpdateCreatureNavigation();
    }

    private static Dictionary<string, Vector2> ReadTemplateSlotPositions(MultiEncounterGroup group)
    {
        var map = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        EncounterModel canonicalComponent = group.CanonicalComponent;
        if (!canonicalComponent.HasScene)
            return map;

        string scenePath = SpecialFightSession.GetEncounterScenePath(canonicalComponent);
        PackedScene? packed = PreloadManager.Cache.GetScene(scenePath);
        if (packed == null)
            return map;

        Control? template = packed.Instantiate<Control>(PackedScene.GenEditState.Disabled);
        if (template == null)
            return map;

        try
        {
            foreach (Node child in template.GetChildren())
            {
                if (child is Marker2D marker)
                    map[marker.Name.ToString()] = marker.Position;
            }
            foreach (MultiEncounterSlotEntry m in group.Members)
            {
                if (!string.IsNullOrEmpty(m.OriginalSlotName) && !map.ContainsKey(m.OriginalSlotName) &&
                    template.GetNodeOrNull<Marker2D>(m.OriginalSlotName) is { } marker)
                    map[m.OriginalSlotName] = marker.Position;
            }
            foreach (string extraSlot in group.ExtraSummonSlots)
            {
                if (!string.IsNullOrEmpty(extraSlot) && !map.ContainsKey(extraSlot) &&
                    template.GetNodeOrNull<Marker2D>(extraSlot) is { } marker)
                    map[extraSlot] = marker.Position;
            }
        }
        finally
        {
            template.Free();
        }
        return map;
    }
}

[HarmonyPatch(typeof(NCombatRoom), "_Ready")]
internal static class NCombatRoom_Ready_SpecialFightPatch
{
    private static readonly FieldInfo VisualsField =
        Reflect.Field(typeof(NCombatRoom), "_visuals");

    private static readonly MethodInfo AdjustScaleMethod =
        Reflect.Method(typeof(NCombatRoom), "AdjustCreatureScaleForAspectRatio", Type.EmptyTypes);

    private static void Postfix(NCombatRoom __instance)
    {
        if (!SpecialFightSession.HasActiveMultiEncounter)
            return;

        if (VisualsField.GetValue(__instance) is not ICombatRoomVisuals visuals)
            return;

        float desiredScale = SpecialFightSession.ComputeTargetCameraScaling();
        Vector2 desiredOffset = SpecialFightSession.ComputeTargetCameraOffset();
        Vector2 vanillaOffset = visuals.Encounter.GetCameraOffset();

        __instance.SceneContainer.Scale = Vector2.One * desiredScale;
        __instance.SceneContainer.Position = __instance.SceneContainer.Position - vanillaOffset + desiredOffset;
        AdjustScaleMethod.Invoke(__instance, null);
    }
}

[HarmonyPatch(typeof(ReattachPower), "DoFadeOutOnAllSegments")]
internal static class ReattachPower_DoFadeOutOnAllSegments_SpecialFightPatch
{
    private static bool Prefix(ReattachPower __instance)
    {
        // Vanilla fades out every creature in CombatState.Enemies because DecimillipedeElite has no other enemies.
        // In multi-elite sandbox fights, fade out and remove only the dead Decimillipede segments.
        if (!SandboxSession.IsCurrent)
            return true;

        ICombatState? combatState = __instance.CombatState;
        if (combatState == null || !combatState.Enemies.Any(e => !e.HasPower<ReattachPower>()))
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
                    concreteState.RemoveCreature(seg);
            }
        }

        return false;
    }

    private static async Task PlayVfxAndRemoveNodesAsync(NMonsterDeathVfx vfx, List<NCreature> nodes)
    {
        await Cmd.Wait(0.25f, ignoreCombatEnd: true);
        await vfx.PlayVfx();
        foreach (NCreature node in nodes)
            node.QueueFreeSafely();
    }
}
