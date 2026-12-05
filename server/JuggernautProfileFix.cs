// Brings the set's armor parts in saved profiles in line with the max durability set in F12, once per server start,
// after the profiles are loaded: when the max durability of a zone was changed, every part of that zone is scaled by
// new/old: a part at 60 / 80 (repaired before) becomes 75 / 100 after 85 -> 106.25. Repair losses and the rate of wear are kept.
//     The values the profiles were last scaled to are kept in config.json (AppliedArmorDurability; none = 85, 1.1.2).
// PMC and scav inventories and pending insurance returns are covered. Changed profiles are saved right away.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Servers;

namespace Juggernaut;

[Injectable(InjectionType.Singleton, OnLoadOrder.SaveCallbacks + 10)]
public class JuggernautProfileFix(SaveServer saveServer, ISptLogger<JuggernautProfileFix> log) : IOnLoad
{
    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        int profiles = 0, parts = 0;
        var cfg = JuggernautSettings.Config;
        // per zone: factor from the max the profiles carry now to the configured one (1 = unchanged)
        var factor = JuggernautSettings.ArmorZones.ToDictionary(z => z, z =>
        {
            var from = JuggernautSettings.Clamp(cfg.AppliedArmorDurability?.GetValueOrDefault(z), JuggernautSettings.MinDurability,
                JuggernautSettings.MaxDurability, JuggernautSettings.DefaultDurability);
            return JuggernautSettings.Durability(z) / from;
        });
        var scaled = factor.Where(f => Math.Abs(f.Value - 1) > 1e-6).Select(f => f.Key).ToList();
        bool allSaved = true;
        try
        {
            foreach (var (id, profile) in saveServer.GetProfiles())
            {
                var lists = new List<List<Item>> { profile?.CharacterData?.PmcData?.Inventory?.Items, profile?.CharacterData?.ScavData?.Inventory?.Items };
                if (profile?.InsuranceList != null) lists.AddRange(profile.InsuranceList.Select(i => i?.Items));
                bool changed = false;
                foreach (var items in lists.Where(l => l != null))
                {
                    foreach (var item in items)
                    {
                        if (!JuggernautItems.PartZones.TryGetValue(item.Template.ToString(), out var zone)) continue;
                        var f = factor[zone];
                        var r = item.Upd?.Repairable;
                        if (Math.Abs(f - 1) <= 1e-6 || r == null) continue;   // no saved durability: the item already uses the template's
                        var max = JuggernautSettings.Durability(zone);
                        r.MaxDurability = Math.Min(max, Math.Round((r.MaxDurability ?? max / f) * f, 2));
                        r.Durability = Math.Min(r.MaxDurability.Value, Math.Round((r.Durability ?? r.MaxDurability.Value / f) * f, 2));
                        parts++; changed = true;
                    }
                }
                if (!changed) continue;
                profiles++;
                try { await saveServer.SaveProfileAsync(id, cancellationToken); }
                catch (Exception ex) { allSaved = false; log.Warning($"[Juggernaut] profile {id}: could not save the updated armor parts: {ex.Message}"); }
            }
        }
        catch (Exception ex) { allSaved = false; log.Error($"[Juggernaut] profile armor update failed: {ex}"); }

        // remember what the profiles carry now, so the next start scales only after another change
        if (allSaved && (cfg.AppliedArmorDurability == null || scaled.Count > 0))
        {
            lock (cfg) cfg.AppliedArmorDurability = new Dictionary<string, double>(cfg.ArmorDurability);
            try { JuggernautSettings.Save(); }
            catch (Exception ex) { log.Warning($"[Juggernaut] could not save config.json: {ex.Message}"); }
        }
        if (profiles > 0 || scaled.Count > 0)
            log.Success($"[Juggernaut] profiles: armor zones rescaled [{string.Join(", ", scaled.Select(z => $"{z} x{factor[z]:0.###}"))}], {parts} armor parts; {profiles} profiles saved");
    }
}
