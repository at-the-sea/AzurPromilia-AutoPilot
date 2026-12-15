using System.IO.Compression;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using OpenCvSharp;

namespace Apn.Desktop;

public sealed partial class Workbench
{
    Frame? frozen;
    CatalogItem[] catalog=[];
    bool loading;
    int previewRequest;
    string? Open(string filter)
    {
        var picker=new OpenFileDialog{Filter=filter};
        return picker.ShowDialog(this)==true?picker.FileName:null;
    }
    string? Destination(string filename)
    {
        var picker=new SaveFileDialog{FileName=filename,Filter="ZIP |*.zip"};
        if(picker.ShowDialog(this)!=true) return null;
        if(File.Exists(picker.FileName)) throw new IOException("请使用新文件名，避免覆盖已有文件");
        return picker.FileName;
    }

    void SendRoutes()
    {
        var saved=Directory.EnumerateFiles(routes,"*.json").Select(file=>
        {
            try { return new { key=Path.GetFileNameWithoutExtension(file),Json.Read<Route>(file).Name }; }
            catch(Exception e) { journal.Note(e.Message); return null; }
        }).Where(v=>v!=null);
        Send("routes",saved);
    }

    string PathFor(string key) => Workshop.Safe(key)?Path.Combine(routes,key+".json"):
        throw new InvalidDataException("无效路线 ID");
    void Store(Route route)
    {
        route.Validate();
        string key=Guid.NewGuid().ToString("N");
        Json.Save(PathFor(key),route);
        SendRoutes();
        Send("route",route);
        Send("notice","已保存独立副本");
    }

    void SendProfile()
    {
        var directory=ProfileDir;
        var profile=Profile.Load(directory);
        string file=Path.Combine(directory,"map.png");
        string? map=null;
        int width=0,height=0;
        if(File.Exists(file))
        {
            using var image=Cv2.ImRead(file,ImreadModes.Color);
            if(!image.Empty())
            {
                width=image.Width; height=image.Height;
                if(width>2400) Cv2.Resize(image,image,new Size(2400,height*2400/width));
                map="data:image/jpeg;base64,"+Convert.ToBase64String(image.ImEncode(".jpg"));
            }
        }
        var missing=new List<string>();
        if(map==null) missing.Add("新芽山谷底图");
        foreach(string id in new[]{"hud","zone","player"})
            if(!profile.Features.ContainsKey(id)) missing.Add(id);
        if(!profile.Features.ContainsKey("heading") && !profile.Features.ContainsKey("camera")) missing.Add("heading 或 camera");
        Send("profile",new{profile.Version,profile.Map,features=profile.Features.Keys,width,height,image=map,missing});
    }

    void Freeze()
    {
        var next=frames.Read()??throw new InvalidOperationException("窗口暂时无画面");
        frozen?.Dispose();
        frozen=next;
        using var image=frozen.View();
        using var color=new Mat();
        Cv2.CvtColor(image,color,ColorConversionCodes.BGRA2BGR);
        using var content=new Mat(color,frozen.Content.Rect);
        Send("frozen","data:image/jpeg;base64,"+Convert.ToBase64String(content.ImEncode(".jpg")));
    }

    void Calibrate(string id,Region selection)
    {
        if(frozen==null || !Workshop.Safe(id) || selection.Width<=0 || selection.Height<=0) throw new InvalidDataException("请截取有效区域");
        var profile=Profile.Load(local);
        if(id is "miniMap" or "bigRegion")
            profile=profile with{Map=id=="miniMap"?profile.Map with {MiniMap=selection}:profile.Map with {BigMap=selection}};
        else
        {
            using var view=frozen.View();
            using var crop=new Mat(view,selection.Pixels(frozen.Content).Rect);
            using var color=new Mat();
            Cv2.CvtColor(crop,color,ColorConversionCodes.BGRA2BGR);
            string file="template-"+id+".png";
            if(!Cv2.ImWrite(Path.Combine(local,file),color)) throw new IOException("保存模板失败");
            var region=id switch
            {
                "player"=>profile.Map.BigMap,
                "camera" or "heading"=>profile.Map.MiniMap,
                _=>new Region(Math.Max(0,selection.X-.03),Math.Max(0,selection.Y-.03),
                    selection.Width+.06,selection.Height+.06)
            };
            profile.Features[id]=new(region,file,.93,frozen.Content.Height);
        }
        Json.Save(Path.Combine(local,"profile.json"),profile);
        SendProfile();
        Send("notice","已保存 "+id);
    }

    void Diagnostics(bool picture)
    {
        if(Destination($"APN-{DateTime.Now:yyyyMMdd-HHmmss}.zip") is not { } file) return;
        using var zip=ZipFile.Open(file,ZipArchiveMode.Create);
        using(var entry=zip.CreateEntry("summary.json").Open())
            JsonSerializer.Serialize(entry,new{app=typeof(Workbench).Assembly.GetName().Version?.ToString(),
                resource=Profile.Load(ProfileDir).Version,config.Source,config.Keys,config.Developer,
                task=engine.Snapshot,latest=journal.Notes,capture.State,capture.SourceNote,dispatch=input?.DispatchNote},Json.FileOptions);
        using var frame=picture?frames.Read():null;
        if(frame!=null)
        {
            using var mat=frame.View();
            using var thumb=new Mat();
            Cv2.Resize(mat,thumb,new Size(480,Math.Max(1,frame.Height*480/frame.Width)));
            using var entry=zip.CreateEntry("preview.jpg").Open();
            entry.Write(thumb.ImEncode(".jpg"));
        }
        Send("notice","已导出诊断摘要");
    }

    async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs message)
    {
        if(message.Source!=Home || browser.CoreWebView2.Source!=Home || exiting) return;
        try
        {
            using var doc=JsonDocument.Parse(message.WebMessageAsJson);
            var root=doc.RootElement;
            string cmd=root.GetProperty("cmd").GetString()!;
            root.TryGetProperty("args",out var args);
            string Arg(string key)=>args.GetProperty(key).GetString()!;
            if(check && cmd is not ("ready" or "rendered" or "preview")) return;
            switch(cmd)
            {
                case "ready":
                    ready=true;
                    Send("config",config);
                    SendRoutes();
                    SendProfile();
                    if(!check) Detect();
                    break;
                case "rendered":
                    if(check) System.Windows.Application.Current.Shutdown(0);
                    break;
                case "bind":
                    engine.Stop();
                    var selected=windows.FirstOrDefault(t=>t.Handle==args.GetInt64());
                    config=config with{Preferred=selected?.Executable};
                    Save(); Bind(selected);
                    break;
                case "detect": Detect(); break;
                case "settings":
                    var keys=args.GetProperty("keys").Deserialize<Bindings>(Json.Web)!;
                    var source=args.GetProperty("source").Deserialize<Source>(Json.Web);
                    if(config.Source!=source || config.Keys!=keys)
                    {
                        engine.Stop();
                        capture.Bind(target,source);
                    }
                    config=config with{Keys=keys,Source=source,Developer=args.GetProperty("developer").GetBoolean()};
                    browser.CoreWebView2.Settings.AreDevToolsEnabled=config.Developer;
                    Save(); break;
                case "preview":
                    var route=args.Deserialize<Route>(Json.Web)!;
                    var profile=Profile.Load(ProfileDir);
                    int request=++previewRequest;
                    var result=await Task.Run(()=>new Ground([..profile.Map.Roads,..route.Corridors??[]],route.Fences).Preview(route));
                    if(request==previewRequest) Send("preview",new{key=route.Key(),segments=result});
                    break;
                case "save": Store(args.Deserialize<Route>(Json.Web)!); break;
                case "load": Send("route",Json.Read<Route>(PathFor(args.GetString()!))); break;
                case "importRoute":
                    if(Open("路线 JSON 或内容包 ZIP|*.json;*.zip") is { } path)
                    {
                        var imported=Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase)
                            ?JsonSerializer.Deserialize<Route>(workshop.ReadRoute(path).Json,Json.Web)
                            :Json.Read<Route>(path);
                        Store(imported??throw new InvalidDataException("路线为空"));
                    }
                    break;
                case "exportRoute":
                    string key=args.GetString()!;
                    if(Destination("route-"+key+".zip") is { } dest) workshop.ExportRoute(key,PathFor(key),dest);
                    break;
                case "start": Start(args); break;
                case "stop": engine.Stop(); break;
                case "pause": TogglePause(); break;
                case "freeze": Freeze(); break;
                case "unfreeze": frozen?.Dispose(); frozen=null; break;
                case "template":
                    Calibrate(Arg("id"),args.GetProperty("area").Deserialize<Region>(Json.Web)!);
                    break;
                case "map":
                    if(Open("PNG 地图 |*.png") is { } file)
                    {
                        using var image=Cv2.ImRead(file,ImreadModes.Color);
                        if(image.Empty()) throw new InvalidDataException("无法读取地图");
                        var spec=Profile.Load(local);
                        double scale=args.GetProperty("scale").GetDouble();
                        if(scale<=0) throw new InvalidDataException("比例须大于 0");
                        File.Copy(file,Path.Combine(local,"map.png"),true);
                        Json.Save(Path.Combine(local,"profile.json"),spec with{Map=spec.Map with{MetersPerPixel=scale,Version=Arg("version")}});
                        SendProfile();
                    }
                    break;
                case "diagnostics": Diagnostics(args.GetBoolean()); break;
                case "history": Send("history",journal.History(args.GetProperty("page").GetInt32(),args.GetProperty("points").GetBoolean())); break;
                case "log": Send("log",journal.Notes); break;
                default: await Package(cmd,args); break;
            }
        }
        catch(Exception e)
        {
            Send("error",e.Message);
            if(check) System.Windows.Application.Current.Shutdown(6);
        }
    }

    async Task Package(string cmd,JsonElement args)
    {
        if(loading) throw new InvalidOperationException("工坊处理中");
        loading=true;
        try
        {
            string Id()=>args.GetProperty("id").GetString()!;
            string Version()=>args.GetProperty("version").GetString()!;
            switch(cmd)
            {
                case "catalog":
                    string url=args.GetString()!;
                    catalog=await workshop.Browse(url);
                    config=config with{Catalog=url};
                    Save(); Send("catalog",catalog); return;
                case "subscribe": await workshop.Subscribe(catalog[args.GetInt32()]); break;
                case "importPackage":
                    if(Open("内容包 |*.zip") is { } file) await Task.Run(()=>workshop.Import(file));
                    break;
                case "folder":
                    var picker=new OpenFolderDialog();
                    if(picker.ShowDialog(this)==true) await Task.Run(()=>workshop.Import(picker.FolderName));
                    break;
                case "exportPackage":
                    if(Destination(Id()+"-"+Version()+".zip") is { } output) workshop.Export(Id(),Version(),output);
                    break;
                case "switch":
                    var path=workshop.CheckedVersion(Id(),Version());
                    var routeFile=Path.Combine(path,"route.json");
                    if(File.Exists(routeFile)) Store(Json.Read<Route>(routeFile));
                    if(File.Exists(Path.Combine(path,"profile.json")))
                    {
                        _=Profile.Load(path);
                        Save(config with{ProfileId=Id(),ProfileVersion=Version()});
                        SendProfile();
                    }
                    break;
                case "disable":
                    workshop.Unsubscribe(Id());
                    if(config.ProfileId!=Id()) break;
                    goto case "local";
                case "local":
                    Save(config with{ProfileId=null,ProfileVersion=null});
                    SendProfile(); break;
                case "installed": break;
                default: throw new InvalidDataException("未知命令");
            }
            var (selectedId,selectedVersion)=(config.ProfileId,config.ProfileVersion);
            Send("installed",await Task.Run(()=>workshop.Installed(selectedId,selectedVersion)));
        }
        finally { loading=false; }
    }
}
