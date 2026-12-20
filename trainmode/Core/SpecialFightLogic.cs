using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TrainMode.Core;

internal sealed record EliteEntrySpec(string Id, string DisplayName);

internal sealed record MultiEliteTargetSpec(
    string Label,
    IReadOnlyList<string> EncounterIds,
    IReadOnlyList<string> DisplayNames);

internal sealed record ParsedEncounterKey(
    IReadOnlyList<string> EncounterIds,
    decimal HpMultiplier,
    bool IsMultiElite);

internal readonly record struct LayoutPoint(float X, float Y);

internal sealed record MultiEliteMemberInput(
    string SlotName,
    float Width,
    float TemplateRelX = 0f,
    float TemplateRelY = 0f,
    bool HasTemplatePos = false);

internal sealed record MultiEliteExtraSlotInput(
    string SlotName,
    float TemplateOffsetFromAnchorX,
    float TemplateOffsetFromAnchorY);

internal sealed record MultiEliteLayoutGroupInput(
    string GroupId,
    IReadOnlyList<MultiEliteMemberInput> Members,
    IReadOnlyList<MultiEliteExtraSlotInput> ExtraSlots);

/// <summary>
/// Pure logic for special practice encounters: HP multipliers (1x, 1.5x, 2x, 3x, 5x),
/// canonical encounter keys, multi-elite combinations (pairs and full-act sets), and
/// non-overlapping enemy layout geometry.
/// </summary>
internal static class SpecialFightLogic
{
    public const string MultiEliteKeyPrefix = "MULTI_ELITE:";
    public const string HpKeyMarker = "@HP_";

    public static readonly IReadOnlyList<decimal> HpMultipliers = new[] { 1m, 1.5m, 2m, 3m, 5m };

    public static decimal GetMultiplierAt(int index) =>
        (uint)index < (uint)HpMultipliers.Count ? HpMultipliers[index] : 1m;

    public static string FormatMultiplier(decimal multiplier)
    {
        decimal clamped = multiplier <= 0m ? 1m : multiplier;
        return clamped.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    }

    public static string FormatMultiplierOptionLabel(decimal multiplier) =>
        FormatMultiplier(multiplier) + " HP";

    public static int ScaleHp(int baseHp, decimal multiplier)
    {
        if (baseHp <= 0 || multiplier <= 1m)
            return baseHp;
        return Math.Max(1, (int)Math.Round(baseHp * multiplier, MidpointRounding.AwayFromZero));
    }

    public static string FormatHpRange(int minHp, int maxHp, decimal multiplier)
    {
        int scaledMin = ScaleHp(minHp, multiplier);
        int scaledMax = ScaleHp(maxHp, multiplier);
        string hp = scaledMin == scaledMax
            ? $"{scaledMin} HP"
            : $"{scaledMin}–{scaledMax} HP";
        return multiplier > 1m ? $"{hp} ({FormatMultiplier(multiplier)})" : hp;
    }

    public static string BuildEncounterKey(IReadOnlyList<string> componentEncounterIds, decimal hpMultiplier)
    {
        if (componentEncounterIds == null || componentEncounterIds.Count == 0)
            throw new ArgumentException("At least one encounter ID is required.", nameof(componentEncounterIds));

        List<string> ids = componentEncounterIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToList();
        if (ids.Count == 0)
            throw new ArgumentException("At least one non-empty encounter ID is required.", nameof(componentEncounterIds));

        string basePart;
        if (ids.Count == 1)
        {
            basePart = ids[0];
        }
        else
        {
            ids.Sort(StringComparer.Ordinal);
            basePart = MultiEliteKeyPrefix + string.Join("+", ids);
        }

        if (hpMultiplier <= 1m)
            return basePart;

        string token = hpMultiplier.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', '_');
        return $"{basePart}{HpKeyMarker}{token}X";
    }

    public static ParsedEncounterKey ParseEncounterKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return new ParsedEncounterKey(Array.Empty<string>(), 1m, IsMultiElite: false);

        string body = key.Trim();
        decimal mult = 1m;

        int markerIdx = body.LastIndexOf(HpKeyMarker, StringComparison.Ordinal);
        if (markerIdx > 0 && body.EndsWith("X", StringComparison.Ordinal))
        {
            string rawToken = body[(markerIdx + HpKeyMarker.Length)..^1].Replace('_', '.');
            if (decimal.TryParse(rawToken, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed) && parsed > 0m)
            {
                mult = parsed;
                body = body[..markerIdx];
            }
        }

        if (body.StartsWith(MultiEliteKeyPrefix, StringComparison.Ordinal))
        {
            string[] parts = body[MultiEliteKeyPrefix.Length..]
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new ParsedEncounterKey(parts, mult, IsMultiElite: parts.Length > 1);
        }

        return new ParsedEncounterKey(new[] { body }, mult, IsMultiElite: false);
    }

    public static string FormatTargetName(IReadOnlyList<string> componentDisplayNames, decimal hpMultiplier)
    {
        string joined = string.Join(" + ", componentDisplayNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim()));
        if (string.IsNullOrEmpty(joined))
            joined = "Fight";
        return hpMultiplier > 1m ? $"{joined} ({FormatMultiplier(hpMultiplier)} HP)" : joined;
    }

    public static IReadOnlyList<MultiEliteTargetSpec> BuildMultiEliteSpecs(IReadOnlyList<EliteEntrySpec> actElites)
    {
        if (actElites == null || actElites.Count < 2)
            return Array.Empty<MultiEliteTargetSpec>();

        var ordered = actElites
            .Where(e => !string.IsNullOrWhiteSpace(e.Id))
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count < 2)
            return Array.Empty<MultiEliteTargetSpec>();

        var result = new List<MultiEliteTargetSpec>();

        for (int i = 0; i < ordered.Count; i++)
        {
            for (int j = i + 1; j < ordered.Count; j++)
            {
                EliteEntrySpec a = ordered[i];
                EliteEntrySpec b = ordered[j];
                result.Add(new MultiEliteTargetSpec(
                    Label: $"Multi-Elite (2): {a.DisplayName} + {b.DisplayName}",
                    EncounterIds: new[] { a.Id, b.Id },
                    DisplayNames: new[] { a.DisplayName, b.DisplayName }));
            }
        }

        if (ordered.Count >= 3)
        {
            result.Add(new MultiEliteTargetSpec(
                Label: $"Multi-Elite (All {ordered.Count}): {string.Join(" + ", ordered.Select(e => e.DisplayName))}",
                EncounterIds: ordered.Select(e => e.Id).ToArray(),
                DisplayNames: ordered.Select(e => e.DisplayName).ToArray()));
        }

        return result;
    }

    public static Dictionary<string, LayoutPoint> ComputeMultiEliteLayout(
        IReadOnlyList<MultiEliteLayoutGroupInput> groups,
        float cameraScaling,
        float baseY = 200f)
    {
        var positions = new Dictionary<string, LayoutPoint>(StringComparer.Ordinal);
        if (groups == null || groups.Count == 0)
            return positions;

        var normalizedGroups = new List<(
            MultiEliteLayoutGroupInput Input,
            List<(string SlotName, float LocalX, float LocalY, float Width)> Members,
            float Width)>(groups.Count);

        foreach (MultiEliteLayoutGroupInput g in groups)
        {
            if (g.Members.Count == 0)
                continue;

            var localMembers = new List<(string SlotName, float LocalX, float LocalY, float Width)>(g.Members.Count);
            float groupWidth;

            if (g.Members.Count == 1)
            {
                float w = Math.Max(120f, g.Members[0].Width);
                localMembers.Add((g.Members[0].SlotName, w * 0.5f, 0f, w));
                groupWidth = w;
            }
            else if (g.Members.All(m => m.HasTemplatePos))
            {
                float minLeft = float.MaxValue;
                float maxRight = float.MinValue;
                float sumY = 0f;
                foreach (MultiEliteMemberInput m in g.Members)
                {
                    float halfW = Math.Max(70f, m.Width) * 0.5f;
                    minLeft = Math.Min(minLeft, m.TemplateRelX - halfW);
                    maxRight = Math.Max(maxRight, m.TemplateRelX + halfW);
                    sumY += m.TemplateRelY;
                }
                float meanY = sumY / g.Members.Count;
                foreach (MultiEliteMemberInput m in g.Members)
                {
                    float w = Math.Max(70f, m.Width);
                    localMembers.Add((m.SlotName, m.TemplateRelX - minLeft, m.TemplateRelY - meanY, w));
                }
                groupWidth = Math.Max(120f, maxRight - minLeft);
            }
            else
            {
                const float intraGap = 28f;
                float x = 0f;
                for (int i = 0; i < g.Members.Count; i++)
                {
                    float w = Math.Max(100f, g.Members[i].Width);
                    float yOff = (i % 2 != 0) ? -36f : 0f;
                    localMembers.Add((g.Members[i].SlotName, x + w * 0.5f, yOff, w));
                    x += w + intraGap;
                }
                groupWidth = Math.Max(120f, x - intraGap);
            }

            normalizedGroups.Add((g, localMembers, groupWidth));
        }

        if (normalizedGroups.Count == 0)
            return positions;

        float safeScale = Math.Clamp(cameraScaling, 0.5f, 1.25f);
        float availRight = 960f / safeScale;
        const float minStartX = 120f;
        const float preferredGap = 52f;
        const float minGap = 18f;

        float sumWidths = normalizedGroups.Sum(ng => ng.Width);
        float gap = preferredGap;
        if (normalizedGroups.Count > 1 && minStartX + sumWidths + (normalizedGroups.Count - 1) * gap > availRight)
        {
            gap = Math.Clamp(
                (availRight - minStartX - sumWidths) / (normalizedGroups.Count - 1),
                minGap,
                preferredGap);
        }

        float totalWidth = sumWidths + Math.Max(0, normalizedGroups.Count - 1) * gap;
        float curX = Math.Max(minStartX, (availRight - totalWidth) * 0.5f);

        for (int gIdx = 0; gIdx < normalizedGroups.Count; gIdx++)
        {
            var (input, members, width) = normalizedGroups[gIdx];
            float groupYOffset = normalizedGroups.Count switch
            {
                <= 1 => 0f,
                2 => gIdx == 1 ? -22f : 0f,
                _ => (gIdx % 3) switch
                {
                    1 => -34f,
                    2 => 8f,
                    _ => 0f,
                },
            };

            float groupLeft = curX;
            float groupRight = curX + width;

            for (int mIdx = 0; mIdx < members.Count; mIdx++)
            {
                var (slotName, localX, localY, _) = members[mIdx];
                positions[slotName] = new LayoutPoint(curX + localX, baseY + groupYOffset + localY);
            }

            if (input.ExtraSlots.Count > 0)
            {
                LayoutPoint anchor = positions[members[0].SlotName];
                PlaceExtraSlots(positions, input.ExtraSlots, anchor, groupLeft, groupRight, availRight);
            }

            curX += width + gap;
        }

        return positions;
    }

    private static void PlaceExtraSlots(
        Dictionary<string, LayoutPoint> positions,
        IReadOnlyList<MultiEliteExtraSlotInput> extraSlots,
        LayoutPoint anchor,
        float groupLeft,
        float groupRight,
        float availRight)
    {
        float minOffX = extraSlots.Min(e => e.TemplateOffsetFromAnchorX);
        float maxOffX = extraSlots.Max(e => e.TemplateOffsetFromAnchorX);
        float rawSpan = maxOffX - minOffX;
        const float maxAllowedSpan = 360f;
        float xScale = rawSpan > maxAllowedSpan ? maxAllowedSpan / rawSpan : 1f;

        var raw = new List<(string SlotName, float X, float Y)>(extraSlots.Count);
        foreach (MultiEliteExtraSlotInput es in extraSlots)
        {
            raw.Add((es.SlotName, anchor.X + es.TemplateOffsetFromAnchorX * xScale, anchor.Y + es.TemplateOffsetFromAnchorY));
        }

        float minX = raw.Min(r => r.X);
        float maxX = raw.Max(r => r.X);
        float lowerBound = Math.Max(110f, groupLeft - 40f);
        float upperBound = Math.Max(groupRight + 120f, availRight - 80f);

        float shiftX = 0f;
        if (minX < lowerBound)
            shiftX = lowerBound - minX;
        else if (maxX > upperBound)
            shiftX = Math.Max(lowerBound - minX, upperBound - maxX);

        foreach (var (slotName, x, y) in raw)
            positions[slotName] = new LayoutPoint(x + shiftX, y);
    }
}
