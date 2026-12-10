using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.TopBar;
using MegaCrit.sts2.Core.Nodes.TopBar;

namespace Bellbound.Runtime;

internal static class ModRuntime
{
    internal const string HarmonyId = "ernes.bellbound";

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
            Log.Error($"[Bellbound] STRICT (dev) build: compatibility preflight threw: {ex}");
            throw new InvalidOperationException("[Bellbound] STRICT (dev) build: compatibility preflight threw.", ex);
#else
            LogDisabled($"compatibility preflight failed: {ex}");
            return false;
#endif
        }

        if (missing.Count > 0)
        {
            string list = string.Join(", ", missing);
#if !PUBLIC_BUILD
            Log.Error($"[Bellbound] STRICT (dev) build: preflight found missing hooks: {list}");
            throw new InvalidOperationException($"[Bellbound] STRICT (dev) build: preflight found missing hooks: {list}");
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
                Log.Info($"[Bellbound] ERROR: patch rollback failed: {rollback}");
            }
#if !PUBLIC_BUILD
            Log.Error($"[Bellbound] STRICT (dev) build: Harmony setup failed: {ex}");
            throw new InvalidOperationException("[Bellbound] STRICT (dev) build: Harmony setup failed.", ex);
#else
            LogDisabled($"Harmony setup failed: {ex}");
            return false;
#endif
        }
    }

    internal static void Disable(string location, Exception ex)
    {
#if !PUBLIC_BUILD
        Log.Error($"[Bellbound] STRICT (dev) build failure in {location}: {ex}");
        ExceptionDispatchInfo.Capture(ex).Throw();
#else
        if (!Enabled)
            return;
        Enabled = false;
        LogDisabled($"{location} failed: {ex}");
#endif
    }

    private static void LogDisabled(string reason) =>
        Log.Info($"[Bellbound] DISABLED — {reason}.");
}

internal static class HookCatalog
{
    internal static IReadOnlyList<string> FindMissing()
    {
        var missing = new List<string>();

        PropertyGetter(typeof(ModelDb), "AllCharacters", missing);
        Method(typeof(LocManager), "LoadTablesFromPath", missing);
        PropertyGetter(typeof(TouchOfOrobas), "RefinementUpgrades", missing);
        PropertyGetter(typeof(ArchaicTooth), "TranscendenceUpgrades", missing);

        PropertyGetter(typeof(CharacterModel), "RunWonAchievement", missing);
        Method(typeof(CharacterModel), "CreateVisuals", missing);
        PropertyGetter(typeof(CharacterModel), "VisualsPath", missing);
        PropertyGetter(typeof(CharacterModel), "IconTexturePath", missing);
        PropertyGetter(typeof(CharacterModel), "IconOutlineTexturePath", missing);
        PropertyGetter(typeof(CharacterModel), "IconPath", missing);
        PropertyGetter(typeof(CharacterModel), "Icon", missing);
        PropertyGetter(typeof(CharacterModel), "IconTexture", missing);
        PropertyGetter(typeof(CharacterModel), "IconOutlineTexture", missing);
        PropertyGetter(typeof(CharacterModel), "EnergyCounterPath", missing);
        PropertyGetter(typeof(CharacterModel), "RestSiteAnimPath", missing);
        PropertyGetter(typeof(CharacterModel), "MerchantAnimPath", missing);
        PropertyGetter(typeof(CharacterModel), "CharacterSelectBg", missing);
        PropertyGetter(typeof(CharacterModel), "CharacterSelectIconPath", missing);
        PropertyGetter(typeof(CharacterModel), "CharacterSelectLockedIconPath", missing);
        PropertyGetter(typeof(CharacterModel), "CharacterSelectTransitionPath", missing);
        PropertyGetter(typeof(CharacterModel), "MapMarkerPath", missing);
        PropertyGetter(typeof(CharacterModel), "TrailPath", missing);
        PropertyGetter(typeof(CharacterModel), "ArmPointingTexturePath", missing);
        PropertyGetter(typeof(CharacterModel), "ArmRockTexturePath", missing);
        PropertyGetter(typeof(CharacterModel), "ArmPaperTexturePath", missing);
        PropertyGetter(typeof(CharacterModel), "ArmScissorsTexturePath", missing);
        PropertyGetter(typeof(CharacterModel), "AttackSfx", missing);
        PropertyGetter(typeof(CharacterModel), "CastSfx", missing);
        PropertyGetter(typeof(CharacterModel), "PowerUpSfx", missing);
        PropertyGetter(typeof(CharacterModel), "AssetPaths", missing);
        PropertyGetter(typeof(CharacterModel), "AssetPathsCharacterSelect", missing);

        PropertyGetter(typeof(CardModel), "Portrait", missing);
        PropertyGetter(typeof(CardModel), "BigPortrait", missing);
        PropertyGetter(typeof(CardModel), "PortraitPath", missing);
        PropertyGetter(typeof(CardModel), "BetaPortraitPath", missing);
        PropertyGetter(typeof(CardModel), "AllPortraitPaths", missing);
        PropertyGetter(typeof(CardModel), "PortraitPngPath", missing);

        PropertyGetter(typeof(CardPoolModel), "FrameMaterial", missing);
        PropertyGetter(typeof(RelicModel), "Icon", missing);
        PropertyGetter(typeof(RelicModel), "IconOutline", missing);
        PropertyGetter(typeof(RelicModel), "BigIcon", missing);
        PropertyGetter(typeof(RelicModel), "PackedIconPath", missing);
        PropertyGetter(typeof(RelicModel), "PackedIconOutlinePath", missing);
        PropertyGetter(typeof(RelicModel), "BigIconPath", missing);

        PropertyGetter(typeof(PotionModel), "Image", missing);
        PropertyGetter(typeof(PotionModel), "Outline", missing);
        PropertyGetter(typeof(PotionModel), "LargeImage", missing);
        PropertyGetter(typeof(PotionModel), "ImagePath", missing);
        PropertyGetter(typeof(PotionModel), "OutlinePath", missing);
        PropertyGetter(typeof(PotionModel), "LargeImagePath", missing);

        PropertyGetter(typeof(PowerModel), "Icon", missing);
        PropertyGetter(typeof(PowerModel), "BigIcon", missing);
        PropertyGetter(typeof(PowerModel), "IconPath", missing);
        PropertyGetter(typeof(PowerModel), "PackedIconPath", missing);
        PropertyGetter(typeof(PowerModel), "ResolvedBigIconPath", missing);

        Method(typeof(NCardLibrary), "_Ready", missing);
        Method(typeof(NCardLibrary), "UpdateCardPoolFilter", missing);
        Field(typeof(NCardLibrary), "_defectFilter", missing);
        Field(typeof(NCardLibrary), "_cardPoolFilters", missing);
        Field(typeof(NCardLibrary), "_poolFilters", missing);

        Method(typeof(NCharacterSelectScreen), "SelectCharacter", missing);
        Field(typeof(NCharacterSelectScreen), "_bgContainer", missing);

        Method(typeof(NCharacterSelectButton), "Init", missing);
        Method(typeof(NCharacterSelectButton), "RefreshState", missing);
        Method(typeof(NCharacterSelectButton), "UnlockIfPossible", missing);
        Method(typeof(NCharacterSelectButton), "DebugUnlock", missing);
        Field(typeof(NCharacterSelectButton), "_character", missing);
        Field(typeof(NCharacterSelectButton), "_icon", missing);
        Field(typeof(NCharacterSelectButton), "_isLocked", missing);

        Method(typeof(MegaCrit.Sts2.Core.Combat.CombatManager), "SetUpCombat", missing);
        Method(typeof(NCombatUi), "Activate", missing);
        Method(typeof(NCombatUi), "Deactivate", missing);
        Field(typeof(NCombatUi), "_energyCounter", missing);
        Method(typeof(NEndTurnButton), "RefreshEnabled", missing);

        Method(typeof(NEnergyCounter), "Create", missing);
        Field(typeof(NEnergyCounter), "_player", missing);
        Field(typeof(NEnergyCounter), "_layers", missing);

        Method(typeof(NRestSiteCharacter), "Create", missing);
        Method(typeof(NMerchantCharacter), "_Ready", missing);
        Method(typeof(NCreature), "SetAnimationTrigger", missing);
        PropertyGetter(typeof(NCreature), "Visuals", missing);
        Method(typeof(NMapMarker), "Initialize", missing);
        Method(typeof(NTopBarPortrait), "Initialize", missing);

        Method(typeof(NRelic), "Reload", missing);
        Field(typeof(NRelic), "_model", missing);
        Method(typeof(NPotion), "Reload", missing);
        Field(typeof(NPotion), "_model", missing);
        Method(typeof(NPower), "Reload", missing);
        Field(typeof(NPower), "_model", missing);
        Field(typeof(NPower), "_icon", missing);
        Field(typeof(NPower), "_powerFlash", missing);

        Method(typeof(NHealthBar), "RefreshForeground", missing);
        Method(typeof(NHealthBar), "RefreshBlockUi", missing);
        Method(typeof(NHealthBar), "SetHpBarContainerSizeWithOffsetsImmediately", missing);
        Field(typeof(NHealthBar), "_creature", missing);
        Field(typeof(NHealthBar), "_hpForegroundContainer", missing);
        Field(typeof(NHealthBar), "_hpForeground", missing);
        Field(typeof(NHealthBar), "_poisonForeground", missing);
        PropertyGetter(typeof(NHealthBar), "MaxFgWidth", missing);
        Method(typeof(NHealthBar), "GetFgWidth", new[] { typeof(int), typeof(float) }, missing);
        Field(typeof(NCreature), "_stateDisplay", missing);
        Field(typeof(NCreatureStateDisplay), "_healthBar", missing);

        return missing;
    }

    private static void Field(Type type, string name, List<string> missing)
    {
        if (AccessTools.Field(type, name) == null)
            missing.Add($"{type.Name}.{name}");
    }

    private static void Method(Type type, string name, List<string> missing)
    {
        if (AccessTools.Method(type, name) == null)
            missing.Add($"{type.Name}.{name}()");
    }

    private static void Method(Type type, string name, Type[] parameters, List<string> missing)
    {
        if (AccessTools.Method(type, name, parameters) == null)
            missing.Add($"{type.Name}.{name}()");
    }

    private static void PropertyGetter(Type type, string name, List<string> missing)
    {
        if (AccessTools.PropertyGetter(type, name) == null)
            missing.Add($"{type.Name}.get_{name}");
    }
}

internal static class CompiledReferences
{
    internal static IReadOnlyList<string> FindUnresolved(Assembly modAssembly)
    {
        var resolvedAssemblies = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
        {
            string? simpleName = loaded.GetName().Name;
            if (simpleName != null && (simpleName == "sts2" || simpleName == "GodotSharp"))
                resolvedAssemblies[simpleName] = loaded;
        }

        var missing = new List<string>();
        foreach (Type type in modAssembly.GetTypes())
        {
            const BindingFlags anyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (MethodInfo method in type.GetMethods(anyMember))
                ScanMethodBody(method, resolvedAssemblies, missing);
            foreach (ConstructorInfo ctor in type.GetConstructors(anyMember))
                ScanMethodBody(ctor, resolvedAssemblies, missing);
        }
        return missing;
    }

    private static void ScanMethodBody(MethodBase caller, Dictionary<string, Assembly> resolvedAssemblies, List<string> missing)
    {
        byte[]? il = caller.GetMethodBody()?.GetILAsByteArray();
        if (il == null || il.Length == 0)
            return;

        Module module = caller.Module;
        Type[]? typeArgs = caller.DeclaringType?.IsGenericType == true ? caller.DeclaringType.GetGenericArguments() : null;
        Type[]? methodArgs = caller is MethodInfo mi && mi.IsGenericMethod ? mi.GetGenericArguments() : null;

        int i = 0;
        while (i < il.Length)
        {
            ushort op = il[i] == 0xFE && i + 1 < il.Length ? (ushort)((0xFE << 8) | il[i + 1]) : il[i];
            int opSize = il[i] == 0xFE ? 2 : 1;
            int tokPos = i + opSize;
            int step = opSize + GetOperandSize(op, il, tokPos);

            if ((op == 0x28 || op == 0x6F || op == 0x73 || op == 0x7B || op == 0x7C || op == 0x7D || op == 0x7E || op == 0x7F) && tokPos + 4 <= il.Length)
            {
                int token = BitConverter.ToInt32(il, tokPos);
                try
                {
                    MemberInfo? member = module.ResolveMember(token, typeArgs, methodArgs);
                    string? asmName = member?.DeclaringType?.Assembly.GetName().Name;
                    if (asmName != null && resolvedAssemblies.ContainsKey(asmName))
                    {
                        // Resolved successfully by CLR
                    }
                }
                catch (Exception ex) when (ex is MissingMethodException or MissingFieldException or TypeLoadException)
                {
                    missing.Add($"{caller.DeclaringType?.Name}.{caller.Name}: {ex.Message}");
                }
                catch
                {
                    // Non-member token or benign generic probe
                }
            }
            i += step;
        }
    }

    private static int GetOperandSize(ushort op, byte[] il, int pos)
    {
        if (op == 0x2D || op == 0x2C || op == 0x2E || op == 0x2F || op == 0x30 || op == 0x31 || op == 0x32 || op == 0x33 || op == 0x34 || op == 0x35 || op == 0x36 || op == 0x37 || op == 0x38 - 1 || op == 0xDE || op == 0x1F || op == 0x0E || op == 0x0F || op == 0x10 || op == 0x11 || op == 0x12 || op == 0x13)
            return 1;
        if (op == 0x2B)
            return 1;
        if (op == 0xFE09 || op == 0xFE0A || op == 0xFE0B || op == 0xFE0C || op == 0xFE0D || op == 0xFE0E)
            return 2;
        if (op == 0x20 || op == 0x22 || op == 0x38 || op == 0x39 || op == 0x3A || op == 0x3B || op == 0x3C || op == 0x3D || op == 0x3E || op == 0x3F || op == 0x40 || op == 0x41 || op == 0x42 || op == 0x43 || op == 0x44 || op == 0xDD || op == 0x28 || op == 0x6F || op == 0x73 || op == 0x7B || op == 0x7C || op == 0x7D || op == 0x7E || op == 0x7F || op == 0x80 || op == 0x70 || op == 0x71 || op == 0x72 || op == 0x74 || op == 0x75 || op == 0x81 || op == 0x8C || op == 0x8D || op == 0xA3 || op == 0xA4 || op == 0xA5 || op == 0xC2 || op == 0xC6 || op == 0xD0 || op == 0xFE06 || op == 0xFE07 || op == 0xFE15 || op == 0xFE16 || op == 0xFE1C || op == 0x29 || op == 0xFE14)
            return 4;
        if (op == 0x21 || op == 0x23)
            return 8;
        if (op == 0x45 && pos + 4 <= il.Length)
            return 4 + 4 * BitConverter.ToInt32(il, pos);
        return 0;
    }
}

internal static class Reflect
{
    internal static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    internal static MethodInfo Method(Type type, string name) =>
        AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);

    internal static MethodInfo Method(Type type, string name, Type[] parameters) =>
        AccessTools.Method(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

    internal static MethodInfo PropertyGetter(Type type, string name) =>
        AccessTools.PropertyGetter(type, name) ?? throw new MissingMethodException(type.FullName, "get_" + name);
}
