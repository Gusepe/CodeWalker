using CodeWalker;
using CodeWalker.GameFiles;
using CodeWalker.World;
using SharpDX;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Replay recorded world collisions or recover HD/prop placements from a failed
// package, without modifying the game or the original package.
static class ZoneRealCollisionTests
{
    // Failed exports predate the manifest. Recover placements from their YMAP and
    // use the generated LOD envelope as a rectangular test zone (not the original contour).
    public static void ReplayPartial(string directory, string game, string output, string sector = null)
    {
        var path = Directory.GetFiles(directory,"*.ymap").Single(p => !p.EndsWith("_occl.ymap"));
        var name = Path.GetFileNameWithoutExtension(path);
        var map = new YmapFile(); map.Load(File.ReadAllBytes(path));
        var hd = map.AllEntities.Where(ZonePackageExporter.IsHd).ToArray();
        sector = sector ?? string.Join("_",name.Split('_').Take(2));
        GTA5Keys.LoadFromPath(game);
        var cache = new GameFileCache(2L * 1024 * 1024 * 1024,60,game,false,"",false,"");
        cache.Init(s=>{},Console.WriteLine);
        var originals = cache.YmapDict.Values.Where(e=>e.Name.StartsWith(sector + "_",StringComparison.OrdinalIgnoreCase))
            .SelectMany(e=>cache.RpfMan.GetFile<YmapFile>(e).AllEntities ?? new YmapEntityDef[0])
            .GroupBy(e=>(uint)e._CEntityDef.archetypeName).ToDictionary(g=>g.Key,g=>g.ToArray());
        var pivots = hd.Where(e=>originals.TryGetValue(e._CEntityDef.archetypeName,out var matches) && matches.Length == 1)
            .Select(e=>originals[e._CEntityDef.archetypeName][0].Position-e.Position).ToArray();
        if (pivots.Length == 0) throw new InvalidOperationException("No unique anchor placement in sector " + sector);
        var pivot = pivots[0];
        if (pivots.Any(p=>(p-pivot).Length()>.005f)) throw new InvalidOperationException("Original placements disagree about the package pivot.");
        var draws = Directory.GetFiles(directory,"*.ydr").Select(p=> { var f = new YdrFile(); f.Load(File.ReadAllBytes(p)); return f.Drawable; }).ToArray();
        var min = draws.Select(d=>d.BoundingBoxMin).Aggregate(Vector3.Min) + pivot;
        var max = draws.Select(d=>d.BoundingBoxMax).Aggregate(Vector3.Max) + pivot;
        var request = new ZonePackageExporter.Request { Name = "partial_collision_replay_" + Guid.NewGuid().ToString("N").Substring(0,8), OutputDirectory = output,
            Pivot = pivot, Polygon = new[] {new Vector2(min.X,min.Y),new Vector2(max.X,min.Y),new Vector2(max.X,max.Y),new Vector2(min.X,max.Y)},
            MinZ = pivot.Z - 1000, MaxZ = pivot.Z + 1000 };
        Console.WriteLine("Replay pivot=" + pivot + "; rectangular LOD envelope=" + min + " .. " + max + "; HD placements=" + hd.Length);
        using (var cancel = new CancellationTokenSource())
        {
            var worker = Task.Run(()=> { while (!cancel.IsCancellationRequested) { cache.ContentThreadProc(); Thread.Sleep(1); } });
            try
            {
                foreach (var source in hd)
                {
                    var def = source._CEntityDef; def.position += pivot;
                    var entity = new YmapEntityDef(map,source.Index,ref def);
                    entity.SetArchetype(cache.GetArchetype(def.archetypeName));
                    if (entity.Archetype == null) throw new InvalidOperationException("Missing HD archetype: " + entity.Name);
                    var draw = ZoneResourceLoader.LoadDrawableAsync(entity.Archetype,cache.GetYdd,cache.GetYdr,cache.GetYft,null,CancellationToken.None).GetAwaiter().GetResult();
                    if (draw == null) throw new InvalidOperationException("Missing HD drawable: " + entity.Name);
                    request.Assets.Add(new ZonePackageExporter.Asset {Entity = entity,Drawable = draw as Drawable,FragmentDrawable = draw as FragDrawable});
                }
            }
            finally { cancel.Cancel(); worker.Wait(); }
        }
        foreach (var entry in cache.RpfMan.EntryDict.Values.OfType<RpfFileEntry>().Where(e=>e.Name.EndsWith(".ybn",StringComparison.OrdinalIgnoreCase)
            && (e.Name.StartsWith(sector + "_",StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("hi@" + sector + "_",StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("ma@" + sector + "_",StringComparison.OrdinalIgnoreCase))))
        {
            var collision = cache.RpfMan.GetFile<YbnFile>(entry);
            var box = new BoundingBox(collision.Bounds.BoxMin,collision.Bounds.BoxMax).Transform(collision.Bounds.Transform);
            if (box.Maximum.X < min.X || box.Minimum.X > max.X || box.Maximum.Y < min.Y || box.Minimum.Y > max.Y) continue;
            request.Collisions.Add(collision); Console.WriteLine("Source: " + entry.Path);
        }
        if (request.Collisions.Count == 0) throw new InvalidOperationException("No world collisions found.");
        var result = new ZonePackageExporter(request,CancellationToken.None).Export(Console.WriteLine);
        foreach (var ybn in Directory.GetFiles(result.Directory,"*.ybn"))
        {
            var binary = new YbnFile(); binary.Load(File.ReadAllBytes(ybn));
            var xml = XmlYbn.GetYbn(File.ReadAllText(ybn + ".xml"));
            ZonePackageExporter.VerifyCollisionCopy(xml.Bounds,binary.Bounds);
            Console.WriteLine("PASS: binary/XML vertex and placement verification: " + Path.GetFileName(ybn));
        }
        Console.WriteLine("PASS: " + result.CollisionTriangles + " collision triangles, " + result.CollisionPrimitives + " native primitives, " + result.PropCollisionParts + " prop parts.");
        Console.WriteLine("Package: " + result.Directory);
    }

    public static void Run(string directory, string game, string output)
    {
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var m = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(directory,"manifest.json")));
        float[] Numbers(object value) => ((System.Collections.IEnumerable)value).Cast<object>().Select(Convert.ToSingle).ToArray();
        var p = Numbers(m["pivot_world"]);
        var request = new ZonePackageExporter.Request {
            Name = "real_collisions_" + Guid.NewGuid().ToString("N").Substring(0,8), OutputDirectory = output,
            Pivot = new Vector3(p[0],p[1],p[2]), MinZ = Convert.ToSingle(m["min_z_world"]), MaxZ = Convert.ToSingle(m["max_z_world"]),
            Polygon = ((System.Collections.IEnumerable)m["polygon_world"]).Cast<object>().Select(Numbers).Select(v=>new Vector2(v[0],v[1])).ToArray() };
        GTA5Keys.LoadFromPath(game);
        var manager = new RpfManager(); manager.Init(game,false,s=>{},Console.WriteLine,false,false);
        var names = File.ReadAllLines(Path.Combine(directory,"COLLISIONS.txt")).Where(s=>s.Contains(".ybn:") && !s.StartsWith("Output "))
            .Select(s=>s.Substring(0,s.IndexOf(':'))).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            var entries = manager.EntryDict.Values.OfType<RpfFileEntry>().Where(e=>string.Equals(e.Name,name,StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 1) throw new InvalidOperationException("Expected one unambiguous source for " + name + "; found " + entries.Length);
            var file = manager.GetFile<YbnFile>(entries[0]); request.Collisions.Add(file);
            Console.WriteLine("Source: " + entries[0].Path);
        }
        if (request.Collisions.Count == 0) throw new InvalidOperationException("No recorded world collision sources.");
        var result = new ZonePackageExporter(request,CancellationToken.None).Export(Console.WriteLine);
        Console.WriteLine("PASS: original zone replay and binary vertex verification. " + result.CollisionTriangles + " triangles, " + result.CollisionPrimitives + " primitives.");
        Console.WriteLine("Package: " + result.Directory);
    }
}
