using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GtaBackend;

/// <summary>
/// JSON-Zeilen-Protokoll über stdin/stdout.
/// Anfrage:  {"id":1,"method":"…","params":{…}}
/// Antwort:  {"id":1,"result":…}  oder  {"id":1,"error":"…"}
/// Ereignis: {"event":"progress","data":{"text":"…","percent":42}}
/// </summary>
public static class Program
{
    static readonly object WriteLock = new();
    static TextWriter Out;

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static void Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        var stdout = Console.OpenStandardOutput();
        Out = new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true };
        // CodeWalker schreibt gelegentlich auf Console – das darf das Protokoll nicht stören.
        Console.SetOut(TextWriter.Null);
        // Umlaute im Protokoll: ohne das schreibt Windows die Fehlertexte in der alten DOS-Kodierung
        Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });

        var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        Send(new JsonObject { ["event"] = "ready" });

        string line;
        while ((line = input.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode id = null;
            try
            {
                var req = JsonNode.Parse(line)!.AsObject();
                id = req["id"]?.DeepClone();
                var method = req["method"]?.GetValue<string>() ?? "";
                var p = req["params"] as JsonObject ?? new JsonObject();
                object result = Dispatch(method, p);
                var resp = new JsonObject { ["id"] = id };
                resp["result"] = result == null ? null : JsonSerializer.SerializeToNode(result, result.GetType(), JsonOpts);
                Send(resp);
            }
            catch (Exception ex)
            {
                var msg = ex is UserError ? ex.Message : $"{ex.Message}";
                Log($"FEHLER: {ex}");
                Send(new JsonObject { ["id"] = id, ["error"] = msg });
            }
        }
    }

    static object Dispatch(string method, JsonObject p) => method switch
    {
        "ping" => new { ok = true, version = "0.1.0" },
        "keys.load" => Keys.Load(p.Str("gtaPath"), p.Str("aesKey")),
        "keys.status" => Keys.Status(),
        "session.open" => Session.Open(p.StrList("paths"), p.Str("sessionDir")),
        "session.analyze" => Session.Analyze(p.Str("sessionDir")),
        "pack.keepVehicles" => PackPick.KeepVehicles(p.Str("sessionDir"), p.StrList("keep")),
        "pack.keepClothing" => PackPick.KeepClothing(p.Str("sessionDir"), p.StrList("keep")),
        "spack.scan" => ServerPack.Scan(p.Str("dir"), p.Str("listFile"), p.Str("work")),
        "spack.peek" => ServerPack.Peek(p.Str("dir"), p.Str("listFile"), p.Str("work"), p.Str("model")),
        "spack.plan" => ServerPack.Plan(p.Str("dir"), p.Str("listFile"), p.StrList("keep"), p.Str("vanillaCache")),
        "spack.build" => ServerPack.Build(p.Str("dir"), p.Str("listFile"), p.StrList("keep"), p.Str("vanillaCache"), p.Str("sessionDir"), p.Str("server"), p.Str("serverName")),
        "spack.info" => ServerPack.Info(p.Str("sessionDir"), p.StrList("include")),
        "spack.touch" => ServerPack.Touch(p.Str("sessionDir"), p.Str("res"), p.StrList("include"), p.Str("listFile")),
        "spack.back" => ServerPack.Back(p.Str("sessionDir"), p.Str("res"), p.StrList("include"), p.Str("dir"), p.Str("listFile"), p.Str("outDir"), p.StrList("own")),
        "spack.done" => ServerPack.Done(p.Str("sessionDir"), p["stamps"]?.ToJsonString() ?? "[]"),
        "pack.merge" => PackPick.Merge(p.Str("from"), p.Str("sessionDir")),
        "textures.list" => Textures.List(p.Str("file")),
        "textures.preview" => Textures.Preview(p.Str("file"), p.Str("name"), p.Int("maxSize", 1024)),
        "textures.export" => Textures.Export(p.Str("file"), p.StrList("names"), p.Str("outDir"), p.Str("format")),
        "textures.replace" => Textures.Replace(p.Str("file"), p.Str("name"), p.Str("image"), p.Str("backupDir")),
        "textures.add" => Textures.Add(p.Str("file"), p.StrList("images"), p.Str("backupDir")),
        "textures.remove" => Textures.Remove(p.Str("file"), p.StrList("names"), p.Str("backupDir")),
        "textures.addMaps" => TextureMaps.Add(new TextureMaps.Request
        {
            File = p.Str("file"), Name = p.Str("name"), BackupDir = p.Str("backupDir"),
            Maps = TextureMaps.Keys.ToDictionary(k => k, k => p.Str(k)),
            FlipGreen = p.Str("flipGreen") == "true", AoStrength = p.Float("aoStrength", 1f), MaxSize = p.Int("maxSize", 0),
            Tile = p.Int("tile", 0), KeepDetail = p.Str("keepDetail") != "false", DetailFile = p.Str("detailFile"),
            Models = p.StrList("models"), MapsInModel = p.Str("mapsInModel") == "true", Scope = p.StrList("scope"),
        }),
        "textures.transform" => Textures.Transform(p.Str("file"), p.StrList("names"), p.Float("ox"), p.Float("oy"), p.Float("rep", 1f), p.Str("backupDir")),
        "live.pixels" => LiveEdit.Pixels(p.Str("file"), p.Str("name"), p.Str("outFile"), p.Str("palFile"), p.Str("palName"), p.Str("tintFile")),
        "live.png" => LiveEdit.ToPng(p.Str("image"), p.Str("outDir")),
        "live.apply" => LiveEdit.Apply(Parse<List<LiveEdit.TexEdit>>(p, "textures"), Parse<List<LiveEdit.Sticker>>(p, "stickers"),
            p.StrList("models"), p.Str("ytd"), p.Str("vehicle") == "true", p.Str("backupDir")),
        "collision.read" => Collision.Read(p.Str("file"), p.Str("outFile"), p.Str("interior") == "true"),
        "collision.related" => Collision.Related(p.Str("sessionDir")),
        "collision.applyModel" => Collision.ApplyModel(p.Str("file"), Parse<List<Collision.Part>>(p, "parts"), p.Str("sessionDir"), p.Str("backupDir")),
        "collision.applyInterior" => Collision.ApplyInterior(p.Str("file"), Parse<List<Collision.Part>>(p, "parts"), Parse<List<Collision.Room>>(p, "rooms"), p.Str("backupDir")),
        "live.stickers" => LiveEdit.List(p.Str("file"), p.StrList("ytds")),
        "live.removeStickers" => LiveEdit.Remove(p.StrList("models"), p.StrList("names"), p.StrList("ytds"), p.Str("backupDir")),
        "blender.prepare" => BlenderBridge.Prepare(p.Str("sessionDir"), p.Str("model"), p.StrList("ytds")),
        "blender.apply" => BlenderBridge.Apply(p.Str("sessionDir"), p.Str("exportDir"), p.Str("model"), p.StrList("ytds"), p.Str("backupDir")),
        "debug.unpaint" => Paintwork.Unpaint(p.Str("file"), p.Str("mode"), p.Str("tex")),
        "debug.yft" => DebugInfo.Yft(p.Str("file")),
        "vehicle.modelEquip" => Emergency.ModelInfo(p.Str("file")),
        "vehicle.equipInfo" => Emergency.Info(p.Str("sessionDir"), p.Str("model"), p.Str("gtaPath"), p.Str("cacheFile"), p.Str("vanillaCache")),
        "vehicle.sirenLibrary" => Emergency.SirenLibrary(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("vanillaCache")),
        "vehicle.equipApply" => Emergency.Apply(p.Str("sessionDir"), p.Str("model"),
            System.Text.Json.JsonSerializer.Deserialize<Emergency.Settings>(p["settings"]?.ToJsonString() ?? "{}", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), p.Str("backupDir"),
            p.Str("gtaPath"), p.Str("cacheFile"), p.Str("vanillaCache")),
        "vehicle.addSirens" => VehicleEdit.AddSirens(p.Str("sessionDir"), p.Str("model"),
            System.Text.Json.JsonSerializer.Deserialize<List<float[]>>(p["points"]?.ToJsonString() ?? "[]"), p["mirror"]?.GetValueKind() == System.Text.Json.JsonValueKind.True, p.Str("backupDir")),
        "vehicle.points" => VehicleEdit.Points(p.Str("sessionDir"), p.Str("model")),
        "vehicle.setPoints" => VehicleEdit.SetPoints(p.Str("sessionDir"), p.Str("model"), Parse<List<VehicleEdit.PointEdit>>(p, "points"), p.Str("backupDir")),
        "vehicle.lampInfo" => Emergency.LampInfo(p.Str("sessionDir"), p.Str("model")),
        "vehicle.lampApply" => Emergency.ApplyLamp(p.Str("sessionDir"), p.Str("model"), Parse<Emergency.LampSettings>(p, "settings"), p.Str("backupDir")),
        "vehicle.removeSirens" => VehicleEdit.RemoveSirens(p.Str("sessionDir"), p.Str("model"), p.Str("backupDir")),
        "vehicle.removeExtra" => VehicleEdit.RemoveExtra(p.Str("sessionDir"), p.Str("model"), p.Int("number", 0), p.Str("backupDir")),
        "vehicle.bakeParts" => VehicleEdit.BakeParts(p.Str("sessionDir"), p.Str("model"),
            System.Text.Json.JsonSerializer.Deserialize<List<VehicleEdit.PartSpec>>(p["parts"]?.ToJsonString() ?? "[]", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), p.Str("backupDir")),
        "debug.yftRoundtrip" => VehicleEdit.Roundtrip(p.Str("file"), p.Str("outFile")),
        "debug.ymt" => Ymt.Roundtrip(p.Str("file"), p.Str("outXml")),
        "debug.extract" => DebugInfo.ExtractFromRpf(p.Str("rpf"), p.Str("entry"), p.Str("out")),
        "debug.hashes" => DebugInfo.FindHashes(p.Str("gtaPath"), p.StrList("hashes")),
        "debug.ymap" => DebugInfo.Ymap(p.Str("file")),
        "debug.ydr" => DebugInfo.Ydr(p.Str("file")),
        "debug.find" => DebugInfo.FindInRpf(p.Str("rpf"), p.Str("term")),
        "debug.skel" => DebugSkel.Compare(p.Str("file")),
        "debug.xml" => DebugXml.ToXml(p.Str("file"), p.Str("outFile")),
        "debug.ydd" => DebugYdd.Info(p.Str("file")),
        "debug.yddDiff" => DebugYddDiff.Compare(p.Str("a"), p.Str("b")),
        "debug.harvestShaders" => ShaderUpgrade.Harvest(p.Str("gtaPath"), p.Str("outFile"), p.Int("minutes", 20)),
        "debug.texMips" => DebugTexMips.Stats(p.Str("file"), p.Str("name")),
        "debug.yftXml" => DebugYftXml.Dump(p.Str("file"), p.Str("outFile"), p.Str("backFile")),
        "map.build" => MapView.Build(p.Str("gtaPath"), p.Str("outFile")),
        "mlo.doorList" => MloCreate.DoorList(p.Str("propsCache")),
        "world.status" => World.Status(p.Str("cacheFile")),
        "world.build" => World.BuildIndex(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("propsCache")),
        "walkin.spots" => WalkIn.Spots(p.Str("worldCache")),
        "walkin.look" => WalkIn.Look(WalkCtx(p), p.Str("name"), p.Floats("pos"), p.Floats("dir"), Parse<List<WalkIn.Opening>>(p, "doors")),
        "walkin.fit" => WalkIn.Fit(WalkCtx(p), Parse<WalkIn.Opening>(p, "door"), p.Str("doorType"), p.Str("arch"), p.Int("floors", 0), Parse<WalkIn.RoomBox>(p, "room"), Parse<List<WalkIn.Opening>>(p, "windows"), Parse<WalkIn.Kept>(p, "keep")),
        "walkin.shape" => WalkIn.Shape(WalkCtx(p), Parse<WalkIn.Plan>(p, "plan"), p.Str("mode") ?? "offen", (p["auto"]?.GetValue<bool>() ?? false), p.Int("add", -1), p.Str("snap"), p.Floats("sides")),
        "walkin.build" => WalkIn.Build(WalkCtx(p), p.Str("sessionDir"), Parse<WalkIn.Plan>(p, "plan"), p.Str("backupDir")),
        "walkin.remove" => WalkIn.Remove(WalkCtx(p), p.Str("sessionDir"), p.Str("name"), p.Str("backupDir")),
        "walkin.list" => WalkIn.List(p.Str("sessionDir")),
        "world.area" => World.Area(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("propsCache"), p.Float("x"), p.Float("y"), p.Float("radius", 120f), p.Int("max", 1500)),
        "world.archGlb" => World.ArchGlb(p.Str("gtaPath"), p.Str("propsCache"), p.Str("propsDir"), p.Str("name"), p.Str("outFile")),
        "mlo.applyNew" => MloCreate.ApplyNew(p.Str("sessionDir"), p.Str("exportDir"), p.Str("name"), p.Str("backupDir")),
        "map.height" => MapView.Height(p.Str("gtaPath"), p.Float("x"), p.Float("y"), p.Str("flipY") == "true"),
        "model.glb" => Model3D.Export(p.Str("file"), p.StrList("ytds"), p.Str("outFile"), p.Str("attachYft"), p.Str("attachBone"), p.Str("livery"), p.StrList("hideBones"), p.Str("variantTexture") == "true", p.Str("areas") == "true"),
        "tuning.list" => Tuning.List(p.Str("sessionDir"), p.Str("model")),
        "tuning.set" => Tuning.Set(p.Str("sessionDir"), p.Str("model"), p.Int("index", -1), p.Str("name"), p.Str("label"), p.Str("type"), p["off"] == null ? null : p.StrList("off"), p.Str("backupDir")),
        "tuning.move" => Tuning.Move(p.Str("sessionDir"), p.Str("model"), p.Int("index", -1), p.Str("name"), p.Int("dir", 1), p.Str("backupDir")),
        "tuning.remove" => Tuning.Remove(p.Str("sessionDir"), p.Str("model"), p.Int("index", -1), p.Str("name"), p.Str("backupDir")),
        "tuning.add" => Tuning.Add(p.Str("sessionDir"), p.Str("model"), System.Text.Json.JsonSerializer.Deserialize<List<Tuning.NewPart>>(p["parts"].ToJsonString(), JsonOpts), p.Str("gtaPath"), p.Str("cacheFile"), p.Str("backupDir")),
        "lod.info" => Lods.Info(p.Str("sessionDir"), p.StrList("files"), p.Str("kind")),
        "lod.make" => Lods.Make(p.Str("sessionDir"), p.StrList("files"), p.Str("kind"), p.Int("strength", 1), p.Str("lighten") == "true", p.Str("backupDir")),
        "lod.clear" => Lods.Clear(p.Str("sessionDir"), p.Str("file"), p.Str("kind"), p.Str("backupDir")),
        "lod.view" => Model3D.ExportLevel(p.Str("file"), p.StrList("ytds"), p.Str("outFile"), p.Int("level", 0)),
        "logos.find" => Logos.Find(p.Str("sessionDir"), p.Str("model")),
        "logos.parts" => Logos.Parts(p.Str("sessionDir"), p.StrList("files")),
        "logos.pick" => Logos.Pick(p.Str("sessionDir"), p.Str("model"), System.Text.Json.JsonSerializer.Deserialize<float[]>(p["point"].ToJsonString())),
        "logos.remove" => Logos.Remove(p.Str("sessionDir"), p.Str("model"), System.Text.Json.JsonSerializer.Deserialize<List<Logos.Item>>(p["items"]?.ToJsonString() ?? "[]", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), p.StrList("parts"), p.Str("backupDir")),
        "logos.clearPrint" => Logos.ClearPrint(p.Str("sessionDir"), p.Str("model"), p.Str("name"), p.StrList("ytds"), p.Str("backupDir")),
        "logos.smooth" => Logos.Smooth(p.Str("sessionDir"), p.Str("model"), System.Text.Json.JsonSerializer.Deserialize<float[]>(p["point"].ToJsonString()), (float)p["radius"].GetValue<double>(), p.StrList("ytds"), p.Str("backupDir")),
        "paintwork.info" => Paintwork.Info(p.Str("sessionDir"), p.Str("model"), p.StrList("ytds")),
        "paintwork.apply" => Paintwork.Apply(p.Str("sessionDir"), p.Str("vanillaCache"), p.Str("model"), p.StrList("ytds"), System.Text.Json.JsonSerializer.Deserialize<List<Paintwork.Choice>>(p["areas"]?.ToJsonString() ?? "[]", new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), p.Str("detail") == "true", p.Str("keep") == "true", p.StrList("parts"), p.Int("size", 2048), p.Str("backupDir")),
        "livery.blank" => Livery.Blank(p.Str("sessionDir"), p.Str("yft"), p.StrList("ytds"), p.Str("backupDir")),
        "livery.spawn" => Livery.Spawn(p.Str("sessionDir"), p.Str("vanillaCache"), p.Str("model"), p.Int("number", 0), p.Str("backupDir")),
        "livery.info" => Livery.Info(p.Str("yft"), p.StrList("ytds"), p.Str("sessionDir"), p.Str("model")),
        "livery.makeSlot" => Livery.MakeSlot(p.Str("sessionDir"), p.Str("vanillaCache"), p.Str("model"), p.StrList("ytds"), p.Str("mode"), p.Int("size", 2048), p.Str("backupDir")),
        "livery.enableFlag" => Livery.EnableFlag(p.Str("sessionDir"), p.Str("vanillaCache"), p.Str("model"), p.Str("backupDir")),
        "livery.addTuning" => Livery.AddTuning(p.Str("sessionDir"), p.Str("model"), p.Str("image"), p.Str("copy"), p.Str("label"), p.Int("size", 2048), p.Str("backupDir")),
        "livery.removeTuning" => Livery.RemoveTuning(p.Str("sessionDir"), p.Str("model"), p.Str("name"), p.Str("backupDir")),
        "livery.template" => Livery.Template(p.Str("yft"), p.Int("size", 2048), p.Str("outFile"), p.Str("bgYtd"), p.Str("bgName")),
        "livery.add" => Livery.Add(p.Str("ytd"), p.Str("base"), p.StrList("images"), p.Str("backupDir")),
        "livery.create" => Livery.Create(p.Str("ytd"), p.Str("base"), p.Int("size", 2048), p.Str("backupDir"), p.Str("copyYtd"), p.Str("copyName")),
        "livery.remove" => Livery.Remove(p.Str("ytd"), p.Str("base"), p.Str("name"), p.Str("backupDir")),
        "audio.info" => Audio.Info(p.Str("sessionDir")),
        "audio.setName" => Audio.SetAudioName(p.Str("sessionDir"), p.Str("model"), p.Str("audioName"), p.Str("backupDir")),
        "audio.wav" => Audio.StreamWav(p.Str("awc"), p.Int("index", 0), p.Str("outFile")),
        "audio.exportAll" => Audio.ExportAll(p.Str("awc"), p.Str("outDir")),
        "audio.replace" => Audio.ReplaceStream(p.Str("awc"), p.Int("index", 0), p.Str("wav"), p.Str("backupDir")),
        "audio.relGet" => Audio.RelXmlGet(p.Str("file")),
        "audio.relSet" => Audio.RelXmlSet(p.Str("file"), p.Str("xml"), p.Str("backupDir")),
        "vanilla.status" => Vanilla.Status(p.Str("cacheFile"), p.Str("gtaPath")),
        "vanilla.build" => Vanilla.Build(p.Str("gtaPath"), p.Str("cacheFile")),
        "vanilla.lookup" => Vanilla.Lookup(p.Str("cacheFile"), p.StrList("models")),
        "gtaVehicles.list" => GtaVehicles.List(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("vanillaCache"), p["build"]?.GetValue<bool>() ?? false),
        "gtaVehicles.fetch" => GtaVehicles.Fetch(p.Str("dir"), p.Str("gtaPath"), p.Str("cacheFile"), p.Str("vanillaCache"), p.Str("model")),
        "model.car" => Model3D.ExportCar(p.Str("file"), p.StrList("ytds"), p.Str("outFile")),
        "gtaVehicles.load" => GtaVehicles.Load(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheFile"), p.Str("vanillaCache"), p.Str("model"), p.Str("newModel"),
            p.Str("displayName"), p["parts"]?.GetValue<bool>() ?? false, p.Str("backupDir")),
        "vehicle.replaceToAddon" => VehicleConvert.ReplaceToAddon(p.Str("sessionDir"), p.Str("cacheFile"), p.Str("oldModel"), p.Str("newModel"),
            p.Str("displayName"), p.Str("makeName"), p.Str("ownHandling") != "false", p.Str("backupDir")),
        "vehicle.rename" => VehicleConvert.RenameAddon(p.Str("sessionDir"), p.Str("oldModel"), p.Str("newModel"), p.Str("displayName"), p.Str("makeName"), p.Str("backupDir")),
        "freemode.base" => Freemode.EnsureBase(p.Str("gtaPath"), p.Str("cacheDir")),
        "freemode.catalogStatus" => Freemode.CatalogStatus(p.Str("cacheFile")),
        "freemode.catalogBuild" => Freemode.BuildCatalog(p.Str("gtaPath"), p.Str("cacheFile")),
        "freemode.browse" => Freemode.Browse(p.Str("cacheFile"), p.Str("ped"), p.Str("comp"), p.Str("coll")),
        "freemode.preview" => Freemode.PreviewItem(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("id"), p.Str("outDir")),
        "clothing.analyze" => ClothingAnalyze(p.Str("sessionDir"), p.Str("cacheFile")),
        "clothing.toAddon" => Clothing.ToAddon(p.Str("sessionDir"), p.StrList("ids"), p.Str("collection"), p.Str("backupDir")),
        "clothing.toReplace" => Clothing.ToReplace(p.Str("sessionDir"), p.Str("id"), p.Int("index", 0), p.Str("backupDir")),
        "clothing.setGender" => Clothing.SetGender(p.Str("sessionDir"), p.Str("id"), p.Str("gender"), p.Str("backupDir")),
        "clothing.delete" => Clothing.Delete(p.Str("sessionDir"), p.Str("id"), p.Str("backupDir")),
        "clothing.addVariant" => Clothing.AddVariant(p.Str("sessionDir"), p.Str("id"), p.StrList("images"), p.Str("backupDir")),
        "clothing.removeVariant" => Clothing.RemoveVariant(p.Str("sessionDir"), p.Str("id"), p.Str("file"), p.Str("backupDir")),
        "clothing.transform" => Clothing.Transform(p.Str("sessionDir"), p.Str("id"), p.Float("dx"), p.Float("dy"), p.Float("dz"), p.Float("scale", 1f), p.Str("backupDir")),
        "clothing.uv" => Clothing.UvTemplate(p.Str("ydd"), p.Int("size", 2048), p.Str("outFile"), p.Str("bgYtd")),
        "clothing.addFromGta" => Clothing.AddFromGta(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheFile"), p.Str("catalogId"), p.Str("collection"), p.Str("keepTextures") != "false", p.Str("replace") == "true"),
        "clothing.prepareWork" => Clothing.PrepareWork(p.Str("sessionDir"), p.Str("id"), p.Str("workDir"), p.Str("ytd")),
        "clothing.applyWork" => Clothing.ApplyWork(p.Str("sessionDir"), p.Str("id"), p.Str("exportDir"), p.Str("ytd"), p.Str("backupDir")),
        "clothing.genderApply" => Clothing.GenderApply(p.Str("sessionDir"), p.Str("id"), p.Str("file")),
        "clothing.genderConvert" => PedRetarget.Convert(p.Str("model"), p.Str("sourceSkel"), p.Str("targetSkel"), p.Str("sourceBase"), p.Str("targetBase"), p.Str("outFile"), p.Float("fit", 1f), p.Float("clearance", 0.003f), p.Int("smoothing", 4)),
        "clothing.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Clothing.Export(p.Str("sessionDir"), o, n)),
        "props.status" => Props.Status(p.Str("cacheFile")),
        "props.build" => Props.Build(p.Str("gtaPath"), p.Str("cacheFile")),
        "props.search" => Props.Search(p.Str("cacheFile"), p.Str("term"), p.Int("max", 200)),
        "props.extract" => PropsExtract(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("name"), p.Str("cacheDir")),
        "mlo.analyze" => Mlo.Analyze(p.Str("sessionDir")),
        "mlo.scene" => Mlo.Scene(p.Str("sessionDir"), p.Str("key"), p.Str("propsCache")),
        "mlo.gtaYtds" => Mlo.GtaYtds(p.Str("sessionDir"), p.Str("file"), p.Str("gtaPath"), p.Str("propsCache"), p.Str("propsDir")),
        "mlo.archGlb" => Mlo.ArchetypeGlb(p.Str("sessionDir"), p.Str("name"), p.Str("gtaPath"), p.Str("propsCache"), p.Str("propsDir"), p.Str("outFile")),
        "mlo.collisionGlb" => Mlo.CollisionGlb(p.Str("ybn"), p.Str("outFile"), p.Floats("mloPos"), p.Floats("mloRot"), p.Floats("clipMin"), p.Floats("clipMax")),
        "mlo.setEntity" => Mlo.SetEntity(p.Str("sessionDir"), p.Str("key"), p.Str("id"), p.Floats("pos"), p.Floats("rot"), p.Floats("scale"), p.Str("backupDir")),
        "mlo.deleteEntity" => Mlo.DeleteEntity(p.Str("sessionDir"), p.Str("key"), p.Str("id"), p.Str("backupDir")),
        "mlo.swapArchetype" => Mlo.SwapArchetype(p.Str("sessionDir"), p.Str("key"), p.Str("id"), p.Str("from"), p.Str("to"), p.Str("backupDir")),
        "mlo.addEntity" => Mlo.AddEntity(p.Str("sessionDir"), p.Str("key"), p.Str("name"), p.Floats("pos"), p.Floats("rot"), p.Int("room", -1), p.Str("copyFrom"), p.Str("backupDir")),
        "mlo.furnishInfo" => Furnish.Info(p.Str("sessionDir"), p.Str("key")),
        "mlo.furnish" => Furnish.Run(p.Str("sessionDir"), p.Str("key"), p.Int("room", 1), p.Str("preset"), p.Int("level", 2), p.Int("seed", 1), p.Str("propsCache"), p.Str("backupDir")),
        "mlo.setPlacement" => Mlo.SetPlacement(p.Str("sessionDir"), p.Str("ymap"), p.Int("index", 0), p.Floats("pos"), p.Floats("rot"), p.Str("backupDir"), Game(p)),
        "mlo.importModel" => Mlo.ImportModel(p.Str("sessionDir"), p.Str("key"), p.Str("ydr"), p.Str("ytd"), p.Str("backupDir")),
        "mlo.ownCopy" => Mlo.OwnCopy(p.Str("sessionDir"), p.Str("key"), p.Str("id"), p.Str("all") == "true", p.Str("from"), p.Str("name"), p.Str("gtaPath"), p.Str("propsCache"), p.Str("propsDir"), p.Str("backupDir")),
        "mlo.oldMaps" => MapCheck.FindOld(p.Str("sessionDir"), Game(p)),
        "mlo.convertMaps" => MapCheck.Convert(p.Str("sessionDir"), Game(p), p.Str("backupDir")),
        "mlo.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Mlo.Export(p.Str("sessionDir"), o, n)),
        "blender.prepareFile" => BlenderBridge.PrepareFile(p.Str("sessionDir"), p.Str("file"), p.Str("workDir"), p.StrList("ytds")),
        "blender.applyFile" => BlenderBridge.ApplyFile(p.Str("sessionDir"), p.Str("file"), p.Str("exportDir"), p.StrList("ytds"), p.Str("backupDir")),
        "anim.analyze" => Animations.Analyze(p.Str("sessionDir")),
        "anim.sampleByName" => Animations.SampleByName(p.Str("file"), p.StrList("names"), p.Int("fps", 30)),
        "anim.sample" => Animations.Sample(p.Str("file"), p.Str("clip"), p.Int("fps", 30)),
        "anim.rig" => Model3D.ExportRig(p.Str("skeleton"), p.StrList("models"), p.StrList("ytds"), p.Str("outFile")),
        "anim.renameClip" => Animations.RenameClip(p.Str("sessionDir"), p.Str("file"), p.Str("clip"), p.Str("name"), p.Str("backupDir")),
        "anim.duplicateClip" => Animations.DuplicateClip(p.Str("sessionDir"), p.Str("file"), p.Str("clip"), p.Str("name"), p.Str("backupDir")),
        "anim.deleteClip" => Animations.DeleteClip(p.Str("sessionDir"), p.Str("file"), p.Str("clip"), p.Str("backupDir")),
        "anim.setTiming" => Animations.SetTiming(p.Str("sessionDir"), p.Str("file"), p.Str("clip"), p.Float("rate", 1f), p.Float("start"), p.Float("end"), p.Str("backupDir")),
        "anim.copyClip" => Animations.CopyClip(p.Str("sessionDir"), p.Str("file"), p.Str("clip"), p.Str("target"), p.Str("name"), p.Str("backupDir")),
        "anim.newDictFromClip" => Animations.NewDictFromClip(p.Str("sessionDir"), p.Str("file"), p.Str("clip"), p.Str("name"), p.Str("backupDir")),
        "anim.renameDict" => Animations.RenameDict(p.Str("sessionDir"), p.Str("file"), p.Str("name"), p.Str("backupDir")),
        "anim.deleteDict" => Animations.DeleteDict(p.Str("sessionDir"), p.Str("file"), p.Str("backupDir")),
        "anim.exportFile" => Animations.ExportFile(p.Str("sessionDir"), p.Str("file"), p.Str("outFile"), p.Str("format")),
        "anim.prepareBlender" => Animations.PrepareBlender(p.Str("sessionDir"), p.Str("file"), p.Str("workDir")),
        "anim.applyBlender" => Animations.ApplyBlender(p.Str("sessionDir"), p.Str("file"), p.Str("exportDir"), p.Str("clip"), p.Str("backupDir")),
        "anim.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Animations.Export(p.Str("sessionDir"), o, n, p.Str("testCommand") != "false", p.Str("holds"))),
        "animal.templates" => Animals.Templates(),
        "animal.fetch" => Animals.Fetch(p.Str("gtaPath"), p.Str("cacheDir"), p.Str("id")),
        "animal.analyze" => Animals.Analyze(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir")),
        "animal.new" => Animals.New(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), p.Str("template"), p.Str("name"), p.Str("label"), p.Float("scale", 1f), p.Str("backupDir")),
        "animal.original" => Animals.EditOriginal(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), p.Str("template")),
        "animal.complete" => Animals.Complete(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), p.Str("name"), p.Str("template")),
        "animal.ownAnims" => Animals.OwnAnims(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), p.Str("name")),
        "animal.scale" => Animals.Scale(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), p.Str("name"), p.Float("factor", 1f), p.Str("backupDir")),
        "animal.rename" => Animals.Rename(p.Str("sessionDir"), p.Str("name"), p.Str("newName"), p.Str("label"), p.Str("backupDir")),
        "animal.delete" => Animals.Delete(p.Str("sessionDir"), p.Str("name"), p.Str("backupDir")),
        "animal.behaviour" => Animals.Behaviour(p.Str("sessionDir"), p.Str("name"), p.Str("template"), p.Str("capsule")),
        "animal.prepareBlender" => Animals.PrepareBlender(p.Str("sessionDir"), p.Str("name"), p.Str("workDir")),
        "animal.applyBlender" => Animals.ApplyBlender(p.Str("sessionDir"), p.Str("name"), p.Str("exportDir"), p.Str("own") == "true", p.Str("backupDir")),
        "animal.fillAnims" => Animals.FillAnims(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), p.Str("name"), p.Str("backupDir")),
        "animal.sameCoat" => Animals.SameCoat(p.Str("sessionDir"), p.Str("name"), p.Str("backupDir")),
        "animal.rig" => Animals.Rig(p.Str("sessionDir"), p.Str("name"), p.Str("outFile")),
        "animal.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, r) => Animals.Export(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("cacheDir"), o, r, p.Str("testCommand") != "false")),
        "wheel.read" => Wheels.Read(p.Str("file"), p.StrList("ytds"), p.Str("outDir")),
        "wheel.build" => Wheels.Build(p.Str("sessionDir"), p.Str("name"), p.Str("spec"), p.Str("backupDir")),
        "wheel.catalog" => Wheels.Catalog(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("build") == "true"),
        "wheel.fetch" => Wheels.Fetch(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("cacheDir"), p.Str("name")),
        "wheel.analyze" => Wheels.Analyze(p.Str("sessionDir"), p.Str("cacheFile")),
        "wheel.save" => Wheels.Save(p.Str("sessionDir"), p.Str("name"), p.Str("label"), p.Int("cat", 0), p.Float("radius", 0.39f), p.Str("replace") == "true", p.Str("recipe"), p.Str("backupDir")),
        "wheel.keep" => Wheels.Keep(p.Str("sessionDir"), p.Str("name"), p.Str("file"), p.Str("asName")),
        "wheel.free" => Wheels.Free(p.Str("sessionDir"), p.Str("name")),
        "wheel.rename" => Wheels.Rename(p.Str("sessionDir"), p.Str("name"), p.Str("newName"), p.Str("backupDir")),
        "wheel.delete" => Wheels.Delete(p.Str("sessionDir"), p.Str("name"), p.Str("backupDir")),
        "wheel.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Wheels.Export(p.Str("sessionDir"), o, n, p.Str("testCommand") != "false")),
        "skin.catalog" => Skin.GtaCatalog(p.Str("gtaPath"), p.Str("cacheFile")),
        "skin.images" => Skin.GtaImages(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("cacheDir"), p.StrList("names")),
        "skin.body" => Skin.Body(p.Str("gtaPath"), p.Str("clothesCache"), p.Str("cacheDir"), p.Str("ped")),
        "skin.mesh" => Skin.MeshOf(p.Str("file"), p.Str("outFile")),
        "skin.reshape" => Skin.Reshape(p.Str("file"), p.Str("positions"), p.Str("cut"), p.Str("backupDir")),
        "skin.import" => SkinPack.Import(p.Str("sessionDir"), p.Str("kind"), p.StrList("paths"), p.Str("cacheFile")),
        "skin.save" => SkinPack.Save(p.Str("sessionDir"), p.Str("kind"), p.Str("notes")),
        "skin.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => SkinPack.Export(p.Str("sessionDir"), o, n, p.Str("kind"), p.Str("testCommand") == "true", p.Str("gtaPath"), p.Str("cacheFile"))),
        "island.analyze" => Islands.Analyze(p.Str("sessionDir")),
        "island.build" => Islands.Build(p.Str("sessionDir"), p.Str("spec"), p.Str("propsCache")),
        "island.save" => Islands.Save(p.Str("sessionDir"), p.Str("name"), p.Str("recipe")),
        "island.delete" => Islands.Delete(p.Str("sessionDir"), p.Str("name")),
        "island.site" => Islands.Site(p.Str("gtaPath"), p.Float("x", 0), p.Float("y", 0), p.Float("radius", 200)),
        "ped.list" => Peds.List(p.Str("pedCache"), Game(p), p.Str("build") == "true"),
        "ped.preview" => Peds.Preview(p.Str("gtaPath"), p.Str("pedCache"), p.Str("pedDir"), Game(p), p.Str("name"), p.Str("outFile")),
        "ped.analyze" => Peds.Analyze(p.Str("sessionDir"), p.Str("pedCache"), p.Str("animDir"), Game(p)),
        "ped.rig" => Peds.RigOf(p.Str("sessionDir"), p.Str("name"), p.Str("look"), p.Str("outFile")),
        "ped.new" => Peds.New(p.Str("sessionDir"), p.Str("pedCache"), p.Str("pedDir"), Game(p), p.Str("template"), p.Str("name"), p.Str("label")),
        "ped.complete" => Peds.Complete(p.Str("sessionDir"), p.Str("pedCache"), p.Str("pedDir"), Game(p), p.Str("name"), p.Str("template")),
        "ped.save" => Peds.Save(p.Str("sessionDir"), p.Str("name"), p.Str("label"), p.Str("look"), p.Str("npcs")),
        "ped.rename" => Peds.Rename(p.Str("sessionDir"), p.Str("pedCache"), Game(p), p.Str("name"), p.Str("newName"), p.Str("backupDir")),
        "ped.delete" => Peds.Delete(p.Str("sessionDir"), p.Str("name"), p.Str("backupDir")),
        "ped.behaviour" => Peds.Behaviour(p.Str("sessionDir"), p.Str("pedCache"), Game(p), p.Str("name"), p.Str("like"), p.Str("walk")),
        "ped.piece" => Peds.PieceFile(p.Str("sessionDir"), p.Str("name"), p.Str("piece")),
        "ped.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Peds.Export(p.Str("sessionDir"), p.Str("pedCache"), Game(p), o, n, p.Str("testCommand") != "false")),
        "mapedit.import" => MapEdit.Import(p.Str("sessionDir"), Game(p)),
        "mapedit.addProps" => MapEdit.AddProps(p.Str("sessionDir"), p.StrList("paths")),
        "mapedit.export" => MapEdit.Export(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), p.Str("state"), Game(p)),
        "island.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Islands.Export(p.Str("sessionDir"), o, n, p.Str("testCommand") != "false")),
        "prop.analyze" => PropPack.Analyze(p.Str("sessionDir")),
        "prop.details" => PropPack.Details(p.Str("sessionDir"), p.Str("file")),
        "prop.ensureArchetypes" => PropPack.EnsureArchetypes(p.Str("sessionDir"), p.Str("ytypName"), p.Str("backupDir")),
        "prop.setLod" => PropPack.SetLod(p.Str("sessionDir"), p.Str("name"), p.Float("lodDist", 150f), p.Str("backupDir")),
        "prop.rename" => PropPack.Rename(p.Str("sessionDir"), p.Str("name"), p.Str("newName"), p.Str("backupDir")),
        "prop.delete" => PropPack.Delete(p.Str("sessionDir"), p.Str("name"), p.Str("backupDir")),
        "prop.addFromGta" => PropPack.AddFromGta(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("propsCache"), p.Str("propsDir"), p.Str("gtaName"), p.Str("newName"), p.Str("ytypName"), p.Str("backupDir")),
        "prop.applyNew" => PropPack.ApplyNew(p.Str("sessionDir"), p.Str("exportDir"), p.Str("name"), p.Str("backupDir")),
        "weapon.analyze" => Weapons.Analyze(p.Str("sessionDir")),
        "weapon.setLabel" => Weapons.SetLabel(p.Str("sessionDir"), p.Str("weapon"), p.Str("text"), p.Str("backupDir")),
        "weapon.gtaStatus" => Weapons.GtaStatus(p.Str("cacheFile"), p.Str("propsCache")),
        "weapon.gtaBuild" => Weapons.BuildGta(p.Str("gtaPath"), p.Str("cacheFile"), p.Str("propsCache")),
        "weapon.gtaSearch" => Weapons.GtaSearch(p.Str("cacheFile"), p.Str("term"), p.Str("parts") == "true"),
        "weapon.gtaExtract" => Weapons.GtaExtract(p.Str("gtaPath"), p.Str("propsCache"), p.Str("cacheFile"), p.Str("model"), p.Str("cacheDir")),
        "weapon.addFromGta" => Weapons.AddFromGta(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("propsCache"), p.Str("cacheFile"), p.Str("model"), p.Str("cacheDir")),
        "weapon.skinInfo" => WeaponSkins.Info(p.Str("sessionDir"), p.Str("cacheFile"), p.Str("model")),
        "weapon.skinCreate" => WeaponSkins.Create(p.Str("sessionDir"), p.Str("gtaPath"), p.Str("propsCache"), p.Str("cacheFile"), p.Str("cacheDir"),
            p.Str("model"), p.Str("label"), p.Str("magazines") != "false", p.Str("backupDir")),
        "weapon.skinLabel" => WeaponSkins.SetLabel(p.Str("sessionDir"), p.Str("component"), p.Str("text")),
        "weapon.skinDelete" => WeaponSkins.Delete(p.Str("sessionDir"), p.Str("component"), p.Str("backupDir")),
        "weapon.skinMerge" => new { merged = WeaponSkins.Consolidate(p.Str("sessionDir")) },
        "weapon.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => Weapons.Export(p.Str("sessionDir"), o, n, p.Str("testCommand") != "false", p.Str("skinCommand") != "false")),
        "prop.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => PropPack.Export(p.Str("sessionDir"), o, n, p.Str("testCommand") != "false", p.Str("backupDir"))),
        "fivem.export" => ExportMerge.Run(p.Str("sessionDir"), p.Str("outDir"), p.Str("resourceName"), Game(p), (o, n) => FiveMExport.Export(p.Str("sessionDir"), o, n)),
        "session.original" => new { name = Session.FindOriginal(p.Str("sessionDir"))?.Name },
        "check.scan" => ServerCheck.Scan(p.Str("root"), p.Str("deep") != "false", p.Str("cancelFile"), Game(p), p.Str("vanillaCache")),
        "check.shrink" => ServerFix.Shrink(p.Str("root"), p.StrList("files"), double.TryParse(p.Str("target"), System.Globalization.CultureInfo.InvariantCulture, out var mb) ? mb : 16),
        "check.remove" => ServerFix.Remove(p.Str("root"), p.StrList("files")),
        "check.manifest" => ServerFix.Manifest(p.Str("root"), p.Str("res"), p.StrList("todo").Select(t => t.Split('\n')).Select(t => (t[0], t.Skip(1).ToList())).ToList()),
        "check.renumber" => ServerFix.Renumber(p.Str("root"), p.Str("kind"), p.Str("id"), p.StrList("files")),
        "check.backups" => ServerFix.Backups(p.Str("root")),
        "check.undo" => ServerFix.Undo(p.Str("dir")),
        "export.big" => ServerFix.Big(p.Str("folder"), 16),
        "export.shrink" => ServerFix.ShrinkExport(p.Str("folder"), p.StrList("files"), 16),
        "file.export" => Session.ExportFile(p.Str("file"), p.Str("outDir")),
        "file.replace" => Session.ReplaceFile(p.Str("file"), p.Str("source"), p.Str("backupDir")),
        _ => throw new UserError($"Unbekannter Befehl: {method}")
    };

    public static void Send(JsonNode node)
    {
        var s = node.ToJsonString();
        lock (WriteLock) { Out.WriteLine(s); }
    }

    public static void Progress(string text, int percent = -1)
    {
        Send(new JsonObject { ["event"] = "progress", ["data"] = new JsonObject { ["text"] = text, ["percent"] = percent } });
    }

    public static void Log(string text)
    {
        try { Console.Error.WriteLine(text); } catch { }
    }

    static object PropsExtract(string gtaPath, string cacheFile, string name, string cacheDir)
    {
        var (model, ytds) = Props.Extract(gtaPath, cacheFile, name, cacheDir);
        if (model == null) throw new UserError($"GTA-Objekt „{name}“ nicht gefunden.");
        return new { model, ytds };
    }

    static object ClothingAnalyze(string sessionDir, string cacheFile)
    {
        if (!string.IsNullOrEmpty(cacheFile)) Freemode.CatalogFile = cacheFile;
        return Clothing.Analyze(sessionDir);
    }

    // ---- kleine Helfer für Parameter ----
    static MapCheck.Game Game(JsonObject p) => new() { Gta = p.Str("gtaPath"), World = p.Str("worldCache"), Props = p.Str("propsCache") };
    static WalkIn.Ctx WalkCtx(JsonObject p) => new() { Gta = p.Str("gtaPath"), World = p.Str("worldCache"), Props = p.Str("propsCache"), PropsDir = p.Str("propsDir") };

    static T Parse<T>(JsonObject o, string key) where T : new() => o[key] == null ? new T()
        : System.Text.Json.JsonSerializer.Deserialize<T>(o[key]!.ToJsonString(), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new T();
    public static string Str(this JsonObject o, string key)
    {
        var n = o[key];
        return n == null ? null : n.GetValue<string>();
    }
    public static int Int(this JsonObject o, string key, int def)
    {
        var n = o[key];
        return n == null ? def : n.GetValue<int>();
    }
    public static float Float(this JsonObject o, string key, float def = 0f)
    {
        var n = o[key];
        if (n == null) return def;
        try { return n.GetValue<float>(); } catch { }
        try { return (float)n.GetValue<double>(); } catch { }
        try { return n.GetValue<int>(); } catch { }
        return float.TryParse(n.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : def;
    }

    public static float[] Floats(this JsonObject o, string key)
    {
        if (o[key] is not JsonArray a) return null;
        return a.Select(x => { try { return x!.GetValue<float>(); } catch { return (float)x!.GetValue<double>(); } }).ToArray();
    }

    public static List<string> StrList(this JsonObject o, string key)
    {
        var n = o[key] as JsonArray;
        return n == null ? new List<string>() : n.Select(x => x!.GetValue<string>()).ToList();
    }
}

/// <summary>Fehler mit verständlicher Meldung für den Nutzer.</summary>
public class UserError : Exception
{
    public UserError(string msg) : base(msg) { }
}
