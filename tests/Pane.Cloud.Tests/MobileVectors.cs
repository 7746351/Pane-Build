using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pane.Contracts;
using Pane.Services.Clipboard;
using Pane.Services.Cloud;
using Pane.Services.Memo;
using static Pane.Services.Cloud.CloudKeys;

internal static partial class Program
{
    const long SampleTime = 1795700000000;
    static string SampleId(string label) => Encode(SHA256.HashData(Encoding.UTF8.GetBytes(label))[..16]);
    static string TextFingerprint(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static JsonObject MobileVectors(string folder)
    {
        var key = SHA256.HashData("mobile167"u8);
        var records = new JsonArray();
        var blocks = new JsonArray();
        var hashes = new JsonArray();
        int count = 0;
        byte[] Nonce()
        {
            byte[] bytes = new byte[12];
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), ++count);
            return bytes;
        }
        void Record(string label,string c,string id,JsonObject body,string? natural = null)
        {
            var nonce = Nonce();
            var json = body.ToJsonString();
            ((IList<JsonNode?>)records).Add(new JsonObject { ["label"]=label, ["c"]=c, ["id"]=id, ["natural_key"]=natural,
                ["plaintext_json"]=json, ["nonce"]=Encode(nonce), ["data"]=SyncCrypto.Encrypt(key,c,id,json,nonce) });
        }
        string Block(string label,string kind,byte[] plain)
        {
            var id = SampleId(label);
            var nonce = Nonce();
            ((IList<JsonNode?>)blocks).Add(new JsonObject { ["kind"]=kind, ["id"]=id, ["plaintext"]=Encode(plain), ["nonce"]=Encode(nonce),
                ["data"]=Encode(SyncCrypto.EncryptBlob(key,id,plain,nonce)) });
            return id;
        }
        JsonObject Clip(string text,string origin) => new()
        {
            ["v"]=1, ["kind"]=ClipboardClassifier.Classify(text).ToString(), ["source"]="", ["origin"]=origin,
            ["at"]=SampleTime, ["copied"]=SampleTime, ["text"]=text, ["h"]=TextFingerprint(text),
            ["pinned"]=false, ["pinAt"]=0, ["tags"]=new JsonArray(), ["tagsAt"]=0
        };
        foreach (string text in new[]{"中文","  中文\r\n末行\t","  中文\n末行\t","e\u0301","é"})
            ((IList<JsonNode?>)hashes).Add(new JsonObject { ["text"]=text, ["h"]=TextFingerprint(text) });
        var clipId = SampleId("clipboard");
        foreach (string path in new[]{"General.ShowTrayIcon","Launcher.CapsuleAvatar"})
            Record(path,"settings",SyncCrypto.Id(key,"settings",path),new(){["v"]=1,["k"]=path,["val"]=true,["at"]=SampleTime},path);
        foreach (string device in new[]{"desktop-a","desktop-b"})
            Record(device,"usage",SyncCrypto.Id(key,"usage",device),new(){["v"]=1,["counts"]=new JsonObject{["fixture"]=1},["at"]=SampleTime},device);
        var clip = Clip("手机文字","ios");
        Record("text","clip",clipId,clip);
        Record("link","clip",SampleId("link"),Clip("https://example.test/","web"));
        foreach (string file in new[]{"colors.png","colors.jpg"})
        {
            var image = File.ReadAllBytes(Path.Combine(folder,file));
            var hash = ClipboardPixels.Hash(image) ?? throw new InvalidDataException(file);
            ((IList<JsonNode?>)hashes).Add(new JsonObject { ["file"]=file, ["h"]=hash });
            var body = Clip("",file.EndsWith(".jpg") ? "ios" : "web");
            body["kind"]="Image"; body["text"]=null; body["h"]=hash;
            body["orig"]=Block(file,"orig",image); body["size"]=image.Length;
            body["thumb"]=Block(file+"-thumb","thumb",image);
            body["width"]=7; body["height"]=5;
            Record(file,"clip",SampleId(file+"-clip"),body);
        }
        var rich = Clip("格式原文","web");
        rich["html"]=Convert.ToBase64String("<b>fixture</b>"u8);
        rich["rtf"]=Convert.ToBase64String(@"{\rtf1 fixture}"u8);
        string editId=SampleId("edit");
        Record("before-edit","clip",editId,rich);
        rich["text"]="https://example.test/edited"; rich["at"]=SampleTime+1;
        rich["h"]=TextFingerprint((string)rich["text"]!); rich["kind"]="Link";
        rich["html"]=null; rich["rtf"]=null;
        Record("after-edit","clip",editId,rich);
        const string tagKey="00112233445566778899aabbccddeeff";
        var tagId=SyncCrypto.Id(key,"cliptags",tagKey);
        var tag=new JsonObject { ["v"]=1, ["key"]=tagKey, ["order"]=0, ["color"]=null };
        int stage=0;
        foreach (var (label,name,color) in new[]{("create","初名",(int?)null),("rename","新名",2),("recolor","新名",4),("delete","",(int?)null)})
        {
            long at=SampleTime+10+stage++;
            if(label=="delete")
                ((IList<JsonNode?>)records).Add(new JsonObject{["label"]="tag-delete",["c"]="cliptags",["id"]=tagId,["deleted"]=true});
            else
            {
                tag["name"]=name; tag["color"]=color; tag["at"]=at;
                Record("tag-"+label,"cliptags",tagId,tag,tagKey);
            }
            clip["tags"]=name.Length==0 ? new JsonArray() : new JsonArray(name);
            clip["tagsAt"]=at;
            Record("clip-"+label,"clip",clipId,clip);
        }
        long ticks=DateTimeOffset.FromUnixTimeMilliseconds(SampleTime).UtcTicks;
        var note=new JsonObject{["v"]=1,["text"]="合成备忘录",["pinned"]=false,["created"]=SampleTime,["modified"]=SampleTime,["tags"]=new JsonArray("初名")};
        void Definition(string label,MemoTag definition)
        {
            string natural="tag/"+definition.Name.ToUpperInvariant();
            Record(label,"notes",SyncCrypto.Id(key,"notes",natural),new JsonObject{["v"]=2,
                ["definition"]=JsonSerializer.SerializeToNode(definition,MemoJson.Default.MemoTag)},natural);
        }
        var first=new MemoTag("初名",2,ticks,ticks);
        Definition("note-tag-create",first);
        Record("note-before","notes",SampleId("note"),note);
        long renamed=ticks+10001;
        Definition("note-tag-retire",first with{Deleted=true,Modified=renamed});
        Definition("note-tag-rename",first with{Name="新名",Modified=renamed});
        note["tags"]=new JsonArray("新名"); note["modified"]=SampleTime+1;
        Record("note-after","notes",SampleId("note"),note);
        foreach(long stamp in new[]{SampleTime-2,SampleTime-1})
            Record("clear-"+stamp,"control",SyncCrypto.Id(key,"control","clip-clear"),new(){["v"]=1,["before"]=stamp,["at"]=stamp},"clip-clear");
        var random=new byte[56000];
        new Random(167).NextBytes(random);
        var longText=Convert.ToBase64String(random);
        var fields=new JsonObject{["text"]=longText,["html"]=null,["rtf"]=null};
        using var buffer=new MemoryStream();
        using(var zip=new DeflateStream(buffer,CompressionLevel.Fastest,true))
            zip.Write(Encoding.UTF8.GetBytes(fields.ToJsonString()));
        Check(buffer.Length>48*1024,"长文字越过实际放块阈值");
        var longClip=Clip(longText,"web");
        longClip.Remove("text");
        longClip["richBlocks"]=new JsonArray(Block("long","rich",buffer.ToArray()));
        Record("long","clip",SampleId("long-clip"),longClip);
        return new(){["data_key"]=Encode(key),["hashes"]=hashes,["records"]=records,["blocks"]=blocks,["long_text"]=longText};
    }

    static void CheckMobileVectors(string folder,bool generate)
    {
        string file=Path.Combine(folder,"mobile.json");
        var generated=MobileVectors(folder);
        string json=generated.ToJsonString(new JsonSerializerOptions(CloudJson.Default.Options){WriteIndented=true}).Replace("\r\n","\n")+"\n";
        if(generate) File.WriteAllText(file,json);
        var saved=JsonNode.Parse(File.ReadAllBytes(file))!;
        Check(File.ReadAllBytes(file).SequenceEqual(Encoding.UTF8.GetBytes(json)),"重生逐字节一致");
        var key=Decode((string)saved["data_key"]!);
        var plaintext=new Dictionary<string,byte[]>();
        foreach(var block in saved["blocks"]!.AsArray().OfType<JsonObject>())
        {
            var id=(string)block["id"]!;
            var bytes=SyncCrypto.DecryptBlob(key,id,Decode((string)block["data"]!));
            Check(bytes.SequenceEqual(Decode((string)block["plaintext"]!)),"块解密 "+id);
            plaintext.Add(id,bytes);
        }
        foreach(var r in saved["records"]!.AsArray().OfType<JsonObject>())
        {
            var c=(string)r["c"]!; var id=(string)r["id"]!;
            if(r["natural_key"] is {} natural) Check(SyncCrypto.Id(key,c,natural.GetValue<string>())==id,"派生 "+id);
            if((bool?)r["deleted"]==true) continue;
            var decrypted=SyncCrypto.Decrypt(key,c,id,(string)r["data"]!);
            Check(decrypted==(string)r["plaintext_json"]!,"明文 "+r["label"]);
            var body=JsonNode.Parse(decrypted)!;
            if(body["richBlocks"] is JsonArray ids)
            {
                using var data=new MemoryStream(ids.SelectMany(i=>plaintext[(string)i!]).ToArray());
                using var zip=new DeflateStream(data,CompressionMode.Decompress);
                Check((string?)JsonNode.Parse(zip)!["text"]==(string?)saved["long_text"],"完整长文字往返");
            }
        }
        var devices=new JsonArray();
        foreach(string? kind in new string?[]{"windows","ios","web",null,"future"})
        {
            var device=new JsonObject{["id"]="d",["name"]="fixture",["current"]=false,["first_seen_at"]=1L,["last_seen_at"]=1L};
            if(kind!=null) device["kind"]=kind;
            ((IList<JsonNode?>)devices).Add(device);
        }
        Check(AccountService.ReadDevices(devices).Select(d=>d.Kind).SequenceEqual(
            new[]{DeviceKind.Windows,DeviceKind.Ios,DeviceKind.Web,DeviceKind.Windows,DeviceKind.Windows}),"设备类型五种输入");
        Vectors(Path.Combine(folder,"kdf-vectors.json"));
        Console.WriteLine($"PASS mobile vectors assertions={checks}");
    }
}
