// Settings shared with the client plugin (F12 menu), stored in config.json next to the DLL.
//   /juggernaut/settings        -> current values (+ whether this profile may change them)
//   /juggernaut/settings/update -> change them; accepted only from the settings owner, then saved
// Owner: SettingsOwnerProfileId; empty = the first profile that changes a setting becomes the owner.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Juggernaut;

public class JuggernautConfig
{
    public double DrainMinutes { get; set; } = 5;        // one power cell powers the set for this long (in raid)
    public bool ThermalEnabled { get; set; } = true;
    public double ThermalRange { get; set; } = 250;      // metres
    public string OutlineColor { get; set; } = "#FF1A1A";
    public string SettingsOwnerProfileId { get; set; } = "";

    // ---- suit (section "4. Suit" in the client F12 menu)
    public double JumpHeight { get; set; } = JuggernautSettings.DefaultJumpHeight;      // jump height multiplier while powered (live)
    // max durability per armor zone (zone keys: JuggernautSettings.ArmorZones); applied at server start
    public Dictionary<string, double> ArmorDurability { get; set; } = JuggernautSettings.DurabilityTable();
    // the max durability saved profiles were last scaled to (bookkeeping of JuggernautProfileFix; missing = 85, the 1.1.2 value)
    public Dictionary<string, double> AppliedArmorDurability { get; set; }

    // ---- raid loot (section "6. Raid loot")
    public double SetLootChance { get; set; } = 1;            // % per raid: suit + helmet spawn together as loose loot
    public List<string> SetLootMaps { get; set; } = new(JuggernautSettings.DefaultSetLootMaps);
    public double CellLootChance { get; set; } = 25;          // power cell weight in containers, % of the Portable Powerbank's weight
    public List<string> CellLootMaps { get; set; } = new(JuggernautSettings.MapIds);

    // ---- Juggernaut raid boss (section "3. Juggernaut boss" in the client F12 menu)
    public bool BossEnabled { get; set; } = true;            // the boss can spawn at all
    public double BossChance { get; set; } = 25;             // % per raid on a boss map
    public List<string> BossMaps { get; set; } = new() { "laboratory" };
    public bool BossTestMode { get; set; } = false;          // 100% on EVERY map, ~10 s after the raid starts
    public bool BossTestUnarmed { get; set; } = false;       // test mode only: boss spawns without his PKP and grenade launcher
    public double BossHealth { get; set; } = 1.5;            // multiplier on Killa's per-part HP (applied live)
    public double BossDamageTaken { get; set; } = 0.35;      // multiplier on all damage the boss takes (client/host)
    public double BossBackDamage { get; set; } = 1.0;        // same, for hits from behind (battery pack)
    public double BossGrenadeDamage { get; set; } = 0.4;     // grenade explosion damage multiplier (applied at server start)
    public double BossGrenadeRadius { get; set; } = 0.5;     // grenade explosion radius multiplier (applied at server start)
    public double BossFireInterval { get; set; } = 0.6;      // min seconds between grenade shots (client/host)
}

public record JuggernautClientSettings : IRequestData
{
    public double DrainMinutes { get; set; }
    public bool ThermalEnabled { get; set; }
    public double ThermalRange { get; set; }
    public string OutlineColor { get; set; }
    // everything below is nullable so that an update from a client that does not send it leaves the stored value alone
    public double? JumpHeight { get; set; }
    public Dictionary<string, double> ArmorDurability { get; set; }
    public double? SetLootChance { get; set; }
    public List<string> SetLootMaps { get; set; }
    public double? CellLootChance { get; set; }
    public List<string> CellLootMaps { get; set; }
    public bool? BossEnabled { get; set; }
    public double? BossChance { get; set; }
    public List<string> BossMaps { get; set; }
    public bool? BossTestMode { get; set; }
    public bool? BossTestUnarmed { get; set; }
    public double? BossHealth { get; set; }
    public double? BossDamageTaken { get; set; }
    public double? BossBackDamage { get; set; }
    public double? BossGrenadeDamage { get; set; }
    public double? BossGrenadeRadius { get; set; }
    public double? BossFireInterval { get; set; }
    public bool CanEdit { get; set; }
    public bool Accepted { get; set; }
}

public static class JuggernautSettings
{
    public const double DefaultJumpHeight = 2.0, DefaultDurability = 85, MinDurability = 10, MaxDurability = 1000;

    /// <summary>Armor zones with their own max durability: 8 suit zones, 4 helmet zones.</summary>
    public static readonly string[] ArmorZones =
        { "torso", "side", "collar", "shoulder", "forearm", "groin", "thigh", "calf", "helmet_top", "helmet_back", "helmet_ears", "helmet_face" };

    /// <summary>Raid maps by server id (lower case), in the order of the client's map flags.</summary>
    public static readonly string[] MapIds =
        { "bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "labyrinth", "lighthouse", "rezervbase",
          "sandbox", "sandbox_high", "shoreline", "tarkovstreets", "woods" };

    public static readonly string[] DefaultSetLootMaps = { "laboratory", "rezervbase", "interchange", "lighthouse", "tarkovstreets" };

    private static string ConfigPath =>
        Path.Combine(Path.GetDirectoryName(typeof(JuggernautSettings).Assembly.Location)!, "config.json");

    public static JuggernautConfig Config { get; private set; } = Load();

    /// <summary>Raised (outside the lock) after the settings were changed from the F12 menu.</summary>
    public static event Action Changed;

    internal static void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { /* a listener must never break the settings route */ }
    }

    /// <summary>Clamps a number to [min, max]; NaN/Infinity fall back to <paramref name="fallback"/>.</summary>
    public static double Clamp(double? value, double min, double max, double fallback) =>
        value is { } v && double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    public static Dictionary<string, double> DurabilityTable() => ArmorZones.ToDictionary(z => z, _ => DefaultDurability);

    /// <summary>Max durability of one armor zone (missing or bad values fall back to the default).</summary>
    public static double Durability(string zone) =>
        Clamp(Config.ArmorDurability?.GetValueOrDefault(zone), MinDurability, MaxDurability, DefaultDurability);

    /// <summary>Known map ids only, lower case, no duplicates, in the canonical order.</summary>
    public static List<string> Maps(IEnumerable<string> maps)
    {
        var wanted = new HashSet<string>((maps ?? Enumerable.Empty<string>()).Where(m => m != null).Select(m => m.Trim().ToLowerInvariant()));
        return MapIds.Where(wanted.Contains).ToList();
    }

    public static bool OnMap(List<string> maps, string mapId) =>
        mapId != null && maps != null && maps.Any(m => string.Equals(m, mapId, StringComparison.OrdinalIgnoreCase));

    private static JuggernautConfig Load()
    {
        JuggernautConfig c;
        try
        {
            c = File.Exists(ConfigPath) ? JsonSerializer.Deserialize<JuggernautConfig>(File.ReadAllText(ConfigPath)) ?? new JuggernautConfig() : new JuggernautConfig();
        }
        catch { c = new JuggernautConfig(); }
        Normalise(c);
        return c;
    }

    // a config.json from 1.1.2 or a hand edit may lack entries or carry junk: fill and clean
    private static void Normalise(JuggernautConfig c)
    {
        var durability = DurabilityTable();
        foreach (var zone in ArmorZones)
            if (c.ArmorDurability != null && c.ArmorDurability.TryGetValue(zone, out var v))
                durability[zone] = Clamp(v, MinDurability, MaxDurability, DefaultDurability);
        c.ArmorDurability = durability;
        c.JumpHeight = Clamp(c.JumpHeight, 1, 4, DefaultJumpHeight);
        c.SetLootChance = Clamp(c.SetLootChance, 0, 100, 1);
        c.CellLootChance = Clamp(c.CellLootChance, 0, 500, 25);
        c.SetLootMaps = Maps(c.SetLootMaps ?? new List<string>(DefaultSetLootMaps));
        c.CellLootMaps = Maps(c.CellLootMaps ?? new List<string>(MapIds));
        c.BossMaps = Maps(c.BossMaps ?? new List<string> { "laboratory" });
    }

    public static void Save()
    {
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, ConfigPath, true);
    }

    public static string Color(string c) =>
        c is { Length: 7 } && c[0] == '#' && Uri.IsHexDigit(c[1]) && Uri.IsHexDigit(c[2]) && Uri.IsHexDigit(c[3]) &&
        Uri.IsHexDigit(c[4]) && Uri.IsHexDigit(c[5]) && Uri.IsHexDigit(c[6]) ? c.ToUpperInvariant() : "#FF1A1A";

    public static JuggernautClientSettings Current(string profileId, bool accepted)
    {
        var c = Config;
        return new JuggernautClientSettings
        {
            DrainMinutes = c.DrainMinutes, ThermalEnabled = c.ThermalEnabled, ThermalRange = c.ThermalRange, OutlineColor = c.OutlineColor,
            JumpHeight = c.JumpHeight, ArmorDurability = new Dictionary<string, double>(c.ArmorDurability),
            SetLootChance = c.SetLootChance, SetLootMaps = new List<string>(c.SetLootMaps),
            CellLootChance = c.CellLootChance, CellLootMaps = new List<string>(c.CellLootMaps),
            BossEnabled = c.BossEnabled, BossChance = c.BossChance, BossMaps = new List<string>(c.BossMaps),
            BossTestMode = c.BossTestMode, BossTestUnarmed = c.BossTestUnarmed, BossHealth = c.BossHealth,
            BossDamageTaken = c.BossDamageTaken, BossBackDamage = c.BossBackDamage, BossGrenadeDamage = c.BossGrenadeDamage,
            BossGrenadeRadius = c.BossGrenadeRadius, BossFireInterval = c.BossFireInterval,
            CanEdit = string.IsNullOrEmpty(c.SettingsOwnerProfileId) || c.SettingsOwnerProfileId == profileId,
            Accepted = accepted,
        };
    }

    /// <summary>Applies an update from the settings owner (caller holds the lock).</summary>
    internal static void Apply(JuggernautConfig c, JuggernautClientSettings info)
    {
        c.DrainMinutes = Math.Clamp(info.DrainMinutes, 0.5, 120);
        c.ThermalEnabled = info.ThermalEnabled;
        c.ThermalRange = Math.Clamp(info.ThermalRange, 10, 1000);
        c.OutlineColor = Color(info.OutlineColor);
        if (info.JumpHeight.HasValue) c.JumpHeight = Clamp(info.JumpHeight, 1, 4, c.JumpHeight);
        if (info.ArmorDurability != null)
            foreach (var zone in ArmorZones)
                if (info.ArmorDurability.TryGetValue(zone, out var v)) c.ArmorDurability[zone] = Clamp(v, MinDurability, MaxDurability, c.ArmorDurability[zone]);
        if (info.SetLootChance.HasValue) c.SetLootChance = Clamp(info.SetLootChance, 0, 100, c.SetLootChance);
        if (info.SetLootMaps != null) c.SetLootMaps = Maps(info.SetLootMaps);
        if (info.CellLootChance.HasValue) c.CellLootChance = Clamp(info.CellLootChance, 0, 500, c.CellLootChance);
        if (info.CellLootMaps != null) c.CellLootMaps = Maps(info.CellLootMaps);
        if (info.BossEnabled.HasValue) c.BossEnabled = info.BossEnabled.Value;
        if (info.BossMaps != null) c.BossMaps = Maps(info.BossMaps);
        if (info.BossTestMode.HasValue) c.BossTestMode = info.BossTestMode.Value;
        if (info.BossTestUnarmed.HasValue) c.BossTestUnarmed = info.BossTestUnarmed.Value;
        if (info.BossChance.HasValue) c.BossChance = Clamp(info.BossChance, 0, 100, c.BossChance);
        if (info.BossHealth.HasValue) c.BossHealth = Clamp(info.BossHealth, 0.1, 20, c.BossHealth);
        if (info.BossDamageTaken.HasValue) c.BossDamageTaken = Clamp(info.BossDamageTaken, 0.01, 10, c.BossDamageTaken);
        if (info.BossBackDamage.HasValue) c.BossBackDamage = Clamp(info.BossBackDamage, 0.01, 10, c.BossBackDamage);
        if (info.BossGrenadeDamage.HasValue) c.BossGrenadeDamage = Clamp(info.BossGrenadeDamage, 0.01, 10, c.BossGrenadeDamage);
        if (info.BossGrenadeRadius.HasValue) c.BossGrenadeRadius = Clamp(info.BossGrenadeRadius, 0.1, 5, c.BossGrenadeRadius);
        if (info.BossFireInterval.HasValue) c.BossFireInterval = Clamp(info.BossFireInterval, 0.1, 30, c.BossFireInterval);
    }

    internal static string Describe(JuggernautConfig c) =>
        $"cell lasts {c.DrainMinutes} min, thermal {(c.ThermalEnabled ? "on" : "off")} {c.ThermalRange} m {c.OutlineColor}; jump x{c.JumpHeight}; " +
        $"durability [{string.Join(", ", ArmorZones.Select(z => $"{z} {c.ArmorDurability[z]}"))}] (restart); " +
        $"set loot {c.SetLootChance}% on [{string.Join(",", c.SetLootMaps)}]; cells {c.CellLootChance}% of powerbank on [{string.Join(",", c.CellLootMaps)}]; " +
        $"boss {(c.BossEnabled ? "on" : "off")} {c.BossChance}% on [{string.Join(",", c.BossMaps)}] test {(c.BossTestMode ? "on" : "off")} hp x{c.BossHealth} " +
        $"dmg x{c.BossDamageTaken} back x{c.BossBackDamage} grenade x{c.BossGrenadeDamage}/r x{c.BossGrenadeRadius} (restart) fire {c.BossFireInterval}s";
}

[Injectable]
public class JuggernautSettingsRouter(JsonUtil json, ISptLogger<JuggernautSettingsRouter> log) : StaticRouter(json,
[
    new RouteAction("/juggernaut/settings", (url, info, sessionId, output, cancellationToken) =>
        new ValueTask<object>(json.Serialize(JuggernautSettings.Current(sessionId.ToString(), false)))),

    new RouteAction<JuggernautClientSettings>("/juggernaut/settings/update", (url, info, sessionId, output, cancellationToken) =>
    {
        var id = sessionId.ToString();
        var c = JuggernautSettings.Config;
        lock (c)
        {
            if (!string.IsNullOrEmpty(c.SettingsOwnerProfileId) && c.SettingsOwnerProfileId != id)
            {
                log.Warning($"[Juggernaut] settings change from profile {id} refused: owner is {c.SettingsOwnerProfileId}");
                return new ValueTask<string>(json.Serialize(JuggernautSettings.Current(id, false)));
            }
            if (string.IsNullOrEmpty(c.SettingsOwnerProfileId)) c.SettingsOwnerProfileId = id;
            JuggernautSettings.Apply(c, info);
            try { JuggernautSettings.Save(); }
            catch (Exception ex) { log.Warning($"[Juggernaut] could not save config.json: {ex.Message}"); }
        }
        JuggernautSettings.RaiseChanged();
        log.Info("[Juggernaut] settings changed from F12: " + JuggernautSettings.Describe(c));
        return new ValueTask<string>(json.Serialize(JuggernautSettings.Current(id, true)));
    })
]);
