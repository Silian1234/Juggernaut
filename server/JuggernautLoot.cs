// Juggernaut gear in raid loot.
//   Set   — very rare: one roll per raid (SetLootChance %, maps SetLootMaps). On success the suit and the helmet (complete,
//           full durability, thermal module included) are placed as loose loot on two free loose-loot points of the map
//           that normally hold large gear (armor, helmets, backpacks, rigs, weapons): the suit on a random one, the helmet on
//           the nearest other one. If two free points cannot be found, neither item spawns.
//   Cells — the power cell joins the static loot pool of every container that can hold a Portable Powerbank (the cell's
//           donor), with CellLootChance % of the powerbank's weight there, on the maps in CellLootMaps. It is a transformer on
//           each map's static loot, so a change in F12 applies from the next raid.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace Juggernaut;

[Injectable(InjectionType.Singleton, OnLoadOrder.Preload + 80)]
public class JuggernautRaidLoot(LocationTable locations, TemplateTable templates, JuggernautItems items, RandomUtil random,
    ISptLogger<JuggernautRaidLoot> log) : IOnLoad
{
    private const string Powerbank = "5af0561e86f7745f5f3ad6ac";
    // base classes of the large gear a point must be able to hold: armor, headwear, backpack, rig, weapon
    private static readonly string[] LargeGear =
        { "5448e54d4bdc2dcc718b4568", "5a341c4086f77401f2541505", "5448e53e4bdc2d60728b4567", "5448e5284bdc2dcb718b4567", "5422acb9af1c889c16000029" };

    private readonly record struct Point(string Id, string LocationId, Vector3 Position, Vector3 Rotation);
    private readonly ConcurrentDictionary<string, List<Point>> _points = new();

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        int maps = 0;
        foreach (var map in JuggernautSettings.MapIds)
        {
            var location = SafeLocation(map);
            if (location?.StaticLoot == null) { log.Warning($"[Juggernaut] loot: map {map} has no static loot, no power cells there"); continue; }
            var id = map;
            location.StaticLoot.AddTransformer(loot => AddCells(id, loot));
            maps++;
        }
        JuggernautSettings.Changed += () =>
        {
            foreach (var map in JuggernautSettings.MapIds) SafeLocation(map)?.StaticLoot?.Clear();
        };
        var c = JuggernautSettings.Config;
        log.Success($"[Juggernaut] loot: power cells in powerbank containers on {maps} maps ({c.CellLootChance}% of the powerbank's weight, maps [{string.Join(",", c.CellLootMaps)}]); " +
                    $"suit + helmet set {c.SetLootChance}% per raid on [{string.Join(",", c.SetLootMaps)}]");
        return Task.CompletedTask;
    }

    private Location SafeLocation(string map)
    {
        try { return locations.GetLocation(map); }
        catch { return null; }
    }

    // ------------------------------------------------------------------ power cells

    private Dictionary<MongoId, StaticLootDetails> AddCells(string map, Dictionary<MongoId, StaticLootDetails> loot)
    {
        try
        {
            var cfg = JuggernautSettings.Config;
            var share = JuggernautSettings.Clamp(cfg.CellLootChance, 0, 500, 25) / 100.0;
            if (loot == null || share <= 0 || !JuggernautSettings.OnMap(cfg.CellLootMaps, map)) return loot;
            var cell = new MongoId(JuggernautItems.Cell);
            var powerbank = new MongoId(Powerbank);
            foreach (var details in loot.Values)
            {
                var pool = details?.ItemDistribution?.ToList();
                var source = pool?.FirstOrDefault(d => d.Tpl == powerbank);
                if (source == null) continue;
                pool.RemoveAll(d => d.Tpl == cell);
                var weight = (source.RelativeProbability ?? 0) * share;
                if (weight <= 0) continue;
                pool.Add(new ItemDistribution { Tpl = cell, RelativeProbability = (float)weight });
                details.ItemDistribution = pool;
            }
        }
        catch (Exception ex) { log.Warning($"[Juggernaut] loot: power cells on {map} skipped: {ex.Message}"); }
        return loot;
    }

    // ------------------------------------------------------------------ suit + helmet

    /// <summary>One roll per raid; on success both items go to two free points, or nothing spawns.</summary>
    public void AddSet(LocationBase map)
    {
        var id = map?.Id?.ToLowerInvariant();
        var cfg = JuggernautSettings.Config;
        if (string.IsNullOrEmpty(id) || !JuggernautSettings.OnMap(cfg.SetLootMaps, id)) return;
        var chance = JuggernautSettings.Clamp(cfg.SetLootChance, 0, 100, 1);
        if (chance <= 0 || !random.GetChance100(chance)) return;

        var loot = map.Loot?.ToList() ?? new List<SpawnpointTemplate>();
        var usedIds = new HashSet<string>(loot.Where(l => l?.Id != null).Select(l => l.Id));
        var usedPositions = loot.Where(l => l?.Position != null).Select(l => l.Position.Value).ToList();
        var free = Points(id).Where(p => !usedIds.Contains(p.Id) && !usedPositions.Any(u => Distance(u, p.Position) < 0.75)).ToList();
        if (free.Count < 2)
        {
            log.Info($"[Juggernaut] loot: set roll succeeded on {id} ({chance}%), but there are not two free large-gear points ({free.Count}): nothing spawned");
            return;
        }
        var suitPoint = free[random.GetInt(0, free.Count - 1)];
        var helmetPoint = free.Where(p => p.Id != suitPoint.Id && Distance(p.Position, suitPoint.Position) >= 0.75)
            .OrderBy(p => Distance(p.Position, suitPoint.Position)).Cast<Point?>().FirstOrDefault();
        if (helmetPoint == null)
        {
            log.Info($"[Juggernaut] loot: set roll succeeded on {id}, but no second point for the helmet: nothing spawned");
            return;
        }
        loot.Add(Spawn("juggernaut_suit", suitPoint, items.BuildKit(JuggernautItems.Suit)));
        loot.Add(Spawn("juggernaut_helmet", helmetPoint.Value, items.BuildKit(JuggernautItems.Helmet)));
        map.Loot = loot;
        log.Info($"[Juggernaut] loot: Juggernaut set spawned on {id} ({chance}% roll): suit at {Fmt(suitPoint.Position)} ({suitPoint.Id}), " +
                 $"helmet at {Fmt(helmetPoint.Value.Position)} ({helmetPoint.Value.Id}), {Distance(suitPoint.Position, helmetPoint.Value.Position).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} m apart");
    }

    private static SpawnpointTemplate Spawn(string name, Point point, List<Item> kit) => new()
    {
        Id = $"{name}_{Guid.NewGuid():N}", IsContainer = false, UseGravity = true, RandomRotation = false,
        Position = point.Position, Rotation = point.Rotation, IsAlwaysSpawn = false, IsGroupPosition = false, GroupPositions = new List<GroupPosition>(),
        Root = kit[0].Id.ToString(), Items = kit.Select(i => i.ToLootItem()).ToList()
    };

    // loose-loot points of a map that can hold large gear, read once per map (only after a successful roll)
    private List<Point> Points(string map) => _points.GetOrAdd(map, m =>
    {
        var result = new List<Point>();
        try
        {
            var spawnpoints = SafeLocation(m)?.LooseLoot?.Value?.Spawnpoints ?? Enumerable.Empty<Spawnpoint>();
            foreach (var sp in spawnpoints)
            {
                var t = sp?.Template;
                if (t?.Position == null || t.IsAlwaysSpawn == true || t.Items == null) continue;
                if (!t.Items.Where(i => string.IsNullOrEmpty(i.ParentId)).Any(i => LargeGear.Any(b => IsUnder(i.Template, b)))) continue;
                result.Add(new Point(t.Id, sp.LocationId, t.Position.Value, t.Rotation ?? new Vector3(0, 0, 0)));
            }
        }
        catch (Exception ex) { log.Warning($"[Juggernaut] loot: could not read loose-loot points of {m}: {ex.Message}"); }
        log.Info($"[Juggernaut] loot: {result.Count} large-gear loose-loot points on {m}");
        return result;
    });

    private bool IsUnder(MongoId tpl, string baseClass)
    {
        var target = new MongoId(baseClass);
        var all = templates.Items;
        for (var i = 0; i < 32 && all.TryGetValue(tpl, out var item); ++i)
        {
            if (item.Parent == target) return true;
            tpl = item.Parent;
        }
        return false;
    }

    private static double Distance(Vector3 a, Vector3 b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static string Fmt(Vector3 v) => FormattableString.Invariant($"({v.X:F1}, {v.Y:F1}, {v.Z:F1})");
}
