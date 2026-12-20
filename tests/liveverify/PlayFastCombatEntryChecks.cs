using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace LiveVerify;

internal static class PlayFastCombatEntryChecks
{
    private const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static async Task VerifyEnemyHpVisibleQuicklyAsync(LiveVerifyContext ctx)
    {
        Assembly? playFastAsm = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "playfast", StringComparison.OrdinalIgnoreCase));
        if (playFastAsm == null)
            return;

        Type? rtType = playFastAsm.GetType("PlayFast.ModRuntime");
        Type? cfgType = playFastAsm.GetType("PlayFast.PlayFastConfig");
        bool enabled = (bool)(rtType?.GetProperty("Enabled", AllStatic)?.GetValue(null) ?? false);
        bool fastCombat = (bool)(cfgType?.GetProperty("FastCombat", AllStatic)?.GetValue(null) ?? false);
        ctx.Assert(enabled, "PlayFast.ModRuntime.Enabled is false before combat-entry HP check");
        if (!enabled || !fastCombat)
            return;

        NCombatRoom? room = NCombatRoom.Instance;
        if (room == null || !GodotObject.IsInstanceValid(room))
        {
            ctx.Fail("NCombatRoom.Instance is null during PlayFast combat-entry HP check");
            return;
        }

        List<NCreature> enemies = room.CreatureNodes
            .Where(c => GodotObject.IsInstanceValid(c) && c.Entity.IsEnemy && c.Entity.IsAlive)
            .ToList();
        if (enemies.Count == 0)
        {
            ctx.Fail("No alive enemy NCreature nodes found for PlayFast HP check");
            return;
        }

        FieldInfo? stateDisplayField = AccessTools.Field(typeof(NCreature), "_stateDisplay");
        FieldInfo? origPosField = AccessTools.Field(typeof(NCreatureStateDisplay), "_originalPosition");
        if (stateDisplayField == null || origPosField == null)
        {
            ctx.Fail("Could not reflect NCreature._stateDisplay or NCreatureStateDisplay._originalPosition");
            return;
        }

        List<NCreatureStateDisplay> displays = enemies
            .Select(e => stateDisplayField.GetValue(e) as NCreatureStateDisplay)
            .Where(d => d != null && GodotObject.IsInstanceValid(d))
            .Cast<NCreatureStateDisplay>()
            .ToList();
        ctx.Assert(displays.Count == enemies.Count,
            $"Expected {enemies.Count} enemy NCreatureStateDisplay nodes, got {displays.Count}");
        if (displays.Count == 0)
            return;

        // Every enemy HP bar created at combat start must finish fading in rapidly (vanilla is 2.3-2.7s).
        bool allVisible = await ctx.WaitUntilAsync(
            () => displays.All(d => GodotObject.IsInstanceValid(d) && d.Visible && d.Modulate.A >= 0.99f),
            1200,
            "PlayFast combat-start enemy HP bars to become fully visible");
        if (!allVisible)
            return;

        // Directly exercise AnimateIn(SpawnedAtCombatStart), AnimateOutSimple, and AnimateInSimple
        // under non-Instant FastMode so the tween speed-scaling is verified regardless of saved prefs.
        NCreatureStateDisplay sample = displays[0];
        Vector2 expectedPos = (Vector2)origPosField.GetValue(sample)!;
        FastModeType savedFastMode = SaveManager.Instance.PrefsSave.FastMode;
        try
        {
            if (savedFastMode == FastModeType.Instant)
                SaveManager.Instance.PrefsSave.FastMode = FastModeType.Fast;

            var sw = Stopwatch.StartNew();
            sample.AnimateIn(HealthBarAnimMode.SpawnedAtCombatStart);
            ctx.Assert(sample.Modulate.A < 0.05f,
                $"Expected AnimateIn(SpawnedAtCombatStart) to reset alpha before fade-in, got {sample.Modulate.A:F2}");
            bool fadedIn = await ctx.WaitUntilAsync(
                () => GodotObject.IsInstanceValid(sample) && sample.Visible && sample.Modulate.A >= 0.99f,
                700,
                "PlayFast AnimateIn(SpawnedAtCombatStart) to finish in <700ms (vanilla is 2300-2700ms)");
            sw.Stop();
            if (fadedIn)
            {
                ctx.Assert(sample.Position.DistanceTo(expectedPos) < 1f,
                    $"HP bar position drifted after AnimateIn: {sample.Position} vs {expectedPos}");
                ctx.LogInfo($"PlayFast AnimateIn(SpawnedAtCombatStart) completed in {sw.ElapsedMilliseconds}ms");
            }

            sw.Restart();
            Tween? outTween = sample.AnimateOutSimple();
            ctx.Assert(outTween != null, "AnimateOutSimple returned null under FastModeType.Fast");
            bool fadedOut = await ctx.WaitUntilAsync(
                () => GodotObject.IsInstanceValid(sample) && sample.Modulate.A <= 0.01f,
                600,
                "PlayFast AnimateOutSimple to finish in <600ms (vanilla is 1000ms)");
            sw.Stop();
            if (fadedOut)
                ctx.LogInfo($"PlayFast AnimateOutSimple completed in {sw.ElapsedMilliseconds}ms");

            sw.Restart();
            sample.AnimateInSimple();
            bool revivedIn = await ctx.WaitUntilAsync(
                () => GodotObject.IsInstanceValid(sample) && sample.Modulate.A >= 0.99f,
                500,
                "PlayFast AnimateInSimple to finish in <500ms (vanilla is 1000ms)");
            sw.Stop();
            if (revivedIn)
                ctx.LogInfo($"PlayFast AnimateInSimple completed in {sw.ElapsedMilliseconds}ms");
        }
        finally
        {
            SaveManager.Instance.PrefsSave.FastMode = savedFastMode;
            if (GodotObject.IsInstanceValid(sample))
            {
                Color c = sample.Modulate;
                c.A = 1f;
                sample.Modulate = c;
                sample.Position = expectedPos;
                sample.Visible = true;
            }
        }

        bool stillEnabled = (bool)(rtType?.GetProperty("Enabled", AllStatic)?.GetValue(null) ?? false);
        ctx.Assert(stillEnabled, "PlayFast.ModRuntime.Enabled became false after HP bar entry checks");
    }
}
