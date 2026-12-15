using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Apn.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        Converters={ new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull
    };
    public static readonly JsonSerializerOptions FileOptions = new(Web){WriteIndented=true};
    public static void Save<T>(string path,T data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(data,FileOptions));
        File.Move(temp,path,true);
    }
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path),Web)
        ?? throw new InvalidDataException("空文件："+Path.GetFileName(path));
}

public record Entry(string Key,int Progress,string Event,long RunId,DateTimeOffset At,World? Point=null);
public sealed class Journal : IDisposable
{
    readonly Channel<Entry> writes = Channel.CreateUnbounded<Entry>(new(){ SingleReader=true });
    readonly Queue<string> notes = new();
    readonly string db;
    readonly Task worker;
    public string[] Notes { get { lock(notes) return [..notes]; } }

    public Journal(string directory)
    {
        Directory.CreateDirectory(directory);
        db=new SqliteConnectionStringBuilder { DataSource=Path.Combine(directory,"activity.db") }.ToString();
        using var conn=Open();
        using var init=conn.CreateCommand();
        init.CommandText="""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS events(
              id INTEGER PRIMARY KEY, task TEXT, progress INTEGER, event TEXT, run INTEGER,
              stamp TEXT, x REAL, y REAL);
            CREATE TABLE IF NOT EXISTS checkpoints(task TEXT PRIMARY KEY, progress INTEGER);
            """;
        init.ExecuteNonQuery();
        worker=Task.Run(WriteLoop);
    }

    SqliteConnection Open()
    {
        var connection=new SqliteConnection(db);
        connection.Open();
        return connection;
    }

    public void Note(string line)
    {
        lock(notes)
        {
            if(notes.Count==80) notes.Dequeue();
            notes.Enqueue($"{DateTime.Now:HH:mm:ss}  {line}");
        }
    }

    public void Record(string key,int progress,string message,long id,World? point=null)
    {
        Note(message);
        writes.Writer.TryWrite(new(key,progress,message,id,DateTimeOffset.Now,point));
    }

    async Task WriteLoop()
    {
        using var connection=Open();
        await foreach(var item in writes.Reader.ReadAllAsync())
        {
            try
            {
                using var tx=connection.BeginTransaction();
                using var cmd=connection.CreateCommand();
                cmd.Transaction=tx;
                cmd.CommandText="""
                  INSERT INTO events(task,progress,event,run,stamp,x,y) VALUES($k,$p,$e,$r,$t,$x,$y);
                  INSERT OR REPLACE INTO checkpoints(task,progress) VALUES($k,$p);
                  DELETE FROM events WHERE id <= (SELECT MAX(id)-10000 FROM events);
                  """;
                cmd.Parameters.AddWithValue("$k",item.Key);
                cmd.Parameters.AddWithValue("$p",item.Progress);
                cmd.Parameters.AddWithValue("$e",item.Event);
                cmd.Parameters.AddWithValue("$r",item.RunId);
                cmd.Parameters.AddWithValue("$t",item.At.ToString("O"));
                cmd.Parameters.AddWithValue("$x",(object?)item.Point?.X??DBNull.Value);
                cmd.Parameters.AddWithValue("$y",(object?)item.Point?.Y??DBNull.Value);
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            catch(SqliteException e) { Note("记录写入失败："+e.Message); }
        }
    }

    public int Progress(string key)
    {
        using var conn=Open();
        using var cmd=conn.CreateCommand();
        cmd.CommandText="SELECT progress FROM checkpoints WHERE task=$k";
        cmd.Parameters.AddWithValue("$k",key);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public List<Entry> History(int page, bool points)
    {
        using var conn=Open();
        using var cmd=conn.CreateCommand();
        cmd.CommandText="SELECT task,progress,event,run,stamp,x,y FROM events WHERE ($all OR x IS NOT NULL) ORDER BY id DESC LIMIT 50 OFFSET $start";
        cmd.Parameters.AddWithValue("$all",!points);
        cmd.Parameters.AddWithValue("$start",Math.Max(0,page)*50L);
        using var rows=cmd.ExecuteReader();
        List<Entry> result=[];
        while(rows.Read()) result.Add(new(rows.GetString(0),rows.GetInt32(1),rows.GetString(2),
            rows.GetInt64(3),DateTimeOffset.Parse(rows.GetString(4)),rows.IsDBNull(5)?null:new(rows.GetDouble(5),rows.GetDouble(6))));
        return result;
    }
    public void Dispose() { writes.Writer.TryComplete(); worker.GetAwaiter().GetResult(); }
}
