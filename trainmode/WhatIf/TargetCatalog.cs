using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using TrainMode.Core;
using TrainMode.Guides;

namespace TrainMode.WhatIf;

internal static class TargetCatalog
{
    internal static List<WhatIfTarget> Build(RunState state, WhatIfDecisionSession session)
    {
        static EliteEntrySpec Entry(EncounterModel e) => new(e.Id.Entry, GuideResolver.SafeLocText(e.Title, e.Id.Entry));
        static ActTargets Describe(ActModel a) => new(a.Id.Entry, GuideResolver.SafeLocText(a.Title, a.Id.Entry),
            a.AllEliteEncounters.DistinctBy(e => e.Id).Select(Entry).ToList(),
            a.AllBossEncounters.DistinctBy(e => e.Id).Select(Entry).ToList());

        var acts = ModelDb.Acts.ToDictionary(a => a.Id.Entry);
        var current = Describe(state.Act.CanonicalInstance);
        if (session.Finished)
            current = current with
            {
                Hallways = state.Act.AllWeakEncounters.Concat(state.Act.AllRegularEncounters)
                    .DistinctBy(e => e.Id).Select(Entry).ToArray(),
            };
        var others = acts.Values.Where(a => a.Id != state.Act.Id).OrderBy(a => a.Index).Select(Describe);
        var bosses = new List<EliteEntrySpec>();
        if (!session.Finished)
        {
            bosses.Add(Entry(state.Act.BossEncounter));
            if (state.Act.SecondBossEncounter is { } second) bosses.Add(Entry(second));
        }
        var fought = PublicPoolReader.GetCurrentActPrimaryRooms(state)
            .Where(r => r.RoomType == RoomType.Elite && r.ModelId != null)
            .Select(r => r.ModelId!.Entry).ToHashSet(StringComparer.Ordinal);
        var specs = TargetCatalogBuilder.Build(current, others,
            session.Finished ? Array.Empty<EncounterProbability>() : PublicPoolReader.GetCurrentMonsterPoolState(state).Distribution,
            session.Finished ? Array.Empty<EncounterProbability>() : PublicPoolReader.GetCurrentElitePoolState(state).Distribution,
            fought, bosses, session.Finished);
        var rows = new List<WhatIfTarget>();
        if (session.PinnedPrimaryTarget is { } pinned)
            rows.Add(pinned with { Section = "Staged Fight", Owner = state.Act.CanonicalInstance });
        foreach (var row in specs)
        {
            bool single = row.Ids.Count == 1;
            if (single && session.PinnedPrimaryTarget?.FixedEncounterId == row.Ids[0]) continue;
            rows.Add(new WhatIfTarget(row.Label, row.Pool != null, single ? row.Ids[0] : null, row.Pool,
                single || row.Pool != null ? null : row.Ids)
            {
                Section = row.Section, Owner = acts[row.ActId], Chance = row.Chance, Fantasy = row.Fantasy,
            });
        }
        // Past runs use the ending inventory. Favor the recorded opponent, without
        // claiming to restore the original combat or inventing a fight for a noncombat ending.
        if (session.Finished && state.MapPointHistory.ElementAtOrDefault(state.CurrentActIndex)?
            .LastOrDefault()?.Rooms.LastOrDefault() is
            { RoomType: RoomType.Monster or RoomType.Elite or RoomType.Boss, ModelId: { } final })
        {
            int index = rows.FindIndex(r => !r.Fantasy && r.FixedEncounterId == final.Entry);
            if (index >= 0)
            {
                var target = rows[index];
                rows.RemoveAt(index);
                rows.Insert(0, target with { Section = "Final encounter · Ending deck" });
            }
        }
        return rows;
    }

    internal static List<EncounterModel> Resolve(WhatIfTarget target, string? seed = null)
    {
        EncounterModel Get(string id) => PublicPoolReader.FindEncounterById(target.Owner, id)
            ?? throw new InvalidOperationException($"Unavailable opponent: {id}.");
        if (target.WeightedPool is not { } pool)
            return target.MultiEncounterIds?.Select(Get).ToList() ?? new() { Get(target.FixedEncounterId!) };
        if (seed == null) return pool.Select(p => Get(p.Id)).ToList();

        string poolId = string.Join("|", pool.Select(ep => ep.Id));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed + "|" + poolId));
        double fraction = (BitConverter.ToUInt64(hash, 0) >> 11) * (1.0 / (1UL << 53));
        double draw = fraction * pool.Sum(p => p.Probability);
        foreach (var p in pool)
        {
            draw -= p.Probability;
            if (draw <= 0) return new() { Get(p.Id) };
        }
        throw new InvalidOperationException("Invalid encounter distribution.");
    }

    internal static List<MonsterModel> Representatives(IReadOnlyList<EncounterModel> encounters) =>
        encounters.SelectMany(e => encounters.Count == 1
                ? e.CanonicalInstance.AllPossibleMonsters
                : e.CanonicalInstance.AllPossibleMonsters.Take(1))
            .Select(m => m.CanonicalInstance).DistinctBy(m => m.Id).ToList();
}
