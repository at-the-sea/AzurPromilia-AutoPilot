using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Apn.Core;

public record Manifest(string Id,string Version,string Author,string Kind,string Game,string Host,string Map,
    Dictionary<string,string> Files)
{
    public bool SameRelease(Manifest other) => Id==other.Id && Version==other.Version &&
        Author==other.Author && Kind==other.Kind && Game==other.Game && Host==other.Host &&
        Map==other.Map && Files.Count==other.Files.Count && Files.All(f=>
            other.Files.TryGetValue(f.Key,out var digest) && string.Equals(f.Value,digest,StringComparison.OrdinalIgnoreCase));
}
public record CatalogItem(string Id,string Version,string Url,string Sha256,string Author,string Kind);
public record Edition(Manifest Info,bool Active,string Source,bool Valid,bool Subscribed=false);
public record RouteFile(string Id,string Version,byte[] Json);

public sealed class Workshop(string root,string game,string map)
{
    static readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false})
        { Timeout=TimeSpan.FromSeconds(45),MaxResponseContentBufferSize=64*1024*1024 };
    const int MaxFile=32*1024*1024;
    static readonly HashSet<string> Allowed=["route","profile","bundle"];
    public static bool Safe(string? name) => name!=null &&
        Regex.IsMatch(name,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,99}\z") && !name.Contains("..") && !name.EndsWith('.') &&
        !Regex.IsMatch(name,@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)",RegexOptions.IgnoreCase);

    static string Check(string name)=>Safe(name)?name:throw new InvalidDataException("无效名称："+name);
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static async Task<byte[]> Download(string url,int limit)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
            uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("仅支持公开 HTTPS 地址");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>limit) throw new InvalidDataException("内容过大");
        using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output=new MemoryStream();
        byte[] buffer=new byte[81920];
        int read;
        while((read=await stream.ReadAsync(buffer,timeout.Token))>0)
        {
            if(output.Length+read>limit) throw new InvalidDataException("内容过大");
            output.Write(buffer,0,read);
        }
        return output.ToArray();
    }

    public async Task<CatalogItem[]> Browse(string url)
    {
        var records=JsonSerializer.Deserialize<CatalogItem[]>(await Download(url,1024*1024),Json.Web)
            ?? throw new InvalidDataException("空目录");
        return records.Where(r=>Safe(r.Id) && Safe(r.Version) && Allowed.Contains(r.Kind)).ToArray();
    }

    public async Task Subscribe(CatalogItem item)
    {
        var bytes=await Download(item.Url,64*1024*1024);
        if(!Hash(bytes).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("下载摘要不匹配");
        using var stream=new MemoryStream(bytes);
        Install(Unzip(stream),item);
    }

    static Dictionary<string,byte[]> Unzip(Stream stream)
    {
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        Dictionary<string,byte[]> files=new(StringComparer.OrdinalIgnoreCase);
        if(zip.Entries.Count>256 || zip.Entries.Sum(e=>e.Length)>64*1024*1024)
            throw new InvalidDataException("文件过多或解压后过大");
        foreach(var entry in zip.Entries)
        {
            if(entry.Length>MaxFile) throw new InvalidDataException("单文件过大");
            string name=Check(entry.FullName);
            byte[] data=new byte[(int)entry.Length];
            using var source=entry.Open();
            source.ReadExactly(data);
            if(source.ReadByte()!=-1) throw new InvalidDataException("异常压缩包");
            files.Add(name,data);
        }
        return files;
    }

    static Dictionary<string,byte[]> Folder(string directory)
    {
        var files=new DirectoryInfo(directory).GetFileSystemInfos();
        if(files.Length>256 || files.Any(f=>f is not FileInfo file || file.Length>MaxFile || file.LinkTarget!=null)
            || files.Cast<FileInfo>().Sum(f=>f.Length)>64*1024*1024)
            throw new InvalidDataException("内容包必须为扁平目录，禁止符号链接");
        return files.ToDictionary(f=>Check(f.Name),f=>File.ReadAllBytes(f.FullName),StringComparer.OrdinalIgnoreCase);
    }

    public void Import(string path)
    {
        if(Directory.Exists(path)) { Install(Folder(path)); return; }
        using var input=File.OpenRead(path);
        Install(Unzip(input));
    }

    Manifest Verify(Dictionary<string,byte[]> files)
    {
        if(!files.TryGetValue("manifest.json",out var definition)) throw new InvalidDataException("缺少 manifest.json");
        var m=JsonSerializer.Deserialize<Manifest>(definition,Json.Web)??throw new InvalidDataException("无效内容清单");
        Check(m.Id); Check(m.Version);
        if(m.Game!=game || m.Map!=map || m.Host!="0.1" || !Allowed.Contains(m.Kind))
            throw new InvalidDataException("游戏、地图、类型或宿主版本不匹配");
        if(m.Files==null || m.Files.Count!=files.Count-1 || m.Files.ContainsKey("manifest.json") ||
            m.Files.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=m.Files.Count ||
            (m.Kind!="profile" && !m.Files.ContainsKey("route.json")) ||
            (m.Kind!="route" && !m.Files.ContainsKey("profile.json")))
            throw new InvalidDataException("包内容和清单不一致");
        foreach(var (name,digest) in m.Files)
        {
            if(!Safe(name) || !files.TryGetValue(name,out var data) || !Hash(data).Equals(digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("校验失败："+name);
            if(name is "route.json" or "profile.json")
            {
                using var doc=JsonDocument.Parse(data);
                if(doc.RootElement.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("配置不是对象");
            }
            else if(!name.EndsWith(".png",StringComparison.Ordinal) || data.Length<24 ||
                !data.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
                (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16))*
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20))>45_000_000)
                throw new InvalidDataException("只允许声明式配置和 PNG："+name);
        }
        return m;
    }

    string Package(string id)=>Path.Combine(root,Check(id));
    public string DirectoryOf(string id,string version)=>Path.Combine(Package(id),"versions",Check(version));
    string Subscription(string id)=>Path.Combine(Package(id),"subscribed.json");
    string Source(string id,string version)=>Path.Combine(Package(id),"sources",Check(version)+".json");

    void Install(Dictionary<string,byte[]> files,CatalogItem? remote=null)
    {
        var m=Verify(files);
        if(remote!=null && (m.Id!=remote.Id || m.Version!=remote.Version || m.Kind!=remote.Kind))
            throw new InvalidDataException("清单与订阅不符");
        string destination=DirectoryOf(m.Id,m.Version);
        if(Directory.Exists(destination))
        {
            if(remote!=null && Verify(Folder(destination)).SameRelease(m))
            {
                Json.Save(Subscription(m.Id),true);
                return;
            }
            throw new InvalidOperationException("此版本已安装但不能替换，现有文件保持原样");
        }
        string temp=Path.Combine(Package(m.Id),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        foreach(var (name,data) in files) File.WriteAllBytes(Path.Combine(temp,name),data);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(temp,destination);
        Json.Save(Source(m.Id,m.Version),remote?.Url??"本地");
        if(remote!=null) Json.Save(Subscription(m.Id),true);
    }

    public RouteFile ReadRoute(string path)
    {
        using var source=File.OpenRead(path);
        var bundle=Unzip(source);
        var manifest=Verify(bundle);
        if(!bundle.TryGetValue("route.json",out var route)) throw new InvalidDataException("内容包中没有路线");
        return new RouteFile(manifest.Id,manifest.Version,route);
    }

    public string CheckedVersion(string id,string version)
    {
        var directory=DirectoryOf(id,version);
        var manifest=Verify(Folder(directory));
        if(id!=manifest.Id || version!=manifest.Version) throw new InvalidDataException("不匹配的资源版本");
        return directory;
    }

    public void Unsubscribe(string id) => Json.Save(Subscription(id),false);

    public List<Edition> Installed(string? profileId,string? profileVersion)
    {
        List<Edition> result=[];
        if(!Directory.Exists(root)) return result;
        foreach(var pkg in Directory.EnumerateDirectories(root))
        {
            string id=Path.GetFileName(pkg);
            string versions=Path.Combine(pkg,"versions");
            if(!Safe(id) || !Directory.Exists(versions)) continue;
            bool subscribed=File.Exists(Subscription(id)) && Json.Read<bool>(Subscription(id));
            foreach(var folder in Directory.EnumerateDirectories(versions))
            {
                string version=Path.GetFileName(folder);
                if(!Safe(version)) continue;
                try
                {
                    var m=Verify(Folder(folder));
                    bool valid=m.Id==id && m.Version==version;
                    result.Add(new(m,valid && id==profileId && version==profileVersion,
                        File.Exists(Source(id,version))?Json.Read<string>(Source(id,version)):"本地",valid,subscribed));
                }
                catch(Exception e) when(e is IOException or JsonException or InvalidDataException)
                {
                    result.Add(new(new(id,version,"?","?",game,"0.1",map,[]),false,e.Message,false));
                }
            }
        }
        return result;
    }

    public void Export(string id,string version,string output)
    {
        var directory=DirectoryOf(id,version);
        Verify(Folder(directory));
        ZipFile.CreateFromDirectory(directory,output);
    }

    public void ExportRoute(string name,string path,string output)
    {
        var data=File.ReadAllBytes(path);
        var m=new Manifest(Check(name),"1.0.0","本地","route",game,"0.1",map,new(){["route.json"]=Hash(data)});
        using var archive=ZipFile.Open(output,ZipArchiveMode.Create);
        using(var s=archive.CreateEntry("manifest.json").Open()) JsonSerializer.Serialize(s,m,Json.FileOptions);
        using(var s=archive.CreateEntry("route.json").Open()) s.Write(data);
    }
}
