// SPDX-License-Identifier: GPL-3.0-or-later
using AETHER;
using System.Buffers.Text;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

internal static class DiagnosticChecks
{
    static void Check(bool success,string what)
    {
        if(!success)throw new InvalidDataException(what);
    }
    static byte[] Unwrap(byte[] data,byte[] key)
    {
        var segments=Encoding.ASCII.GetString(data).Split('.');
        Check(segments.Length==5&&segments[1]=="","JWE envelope");
        using var header=JsonDocument.Parse(Base64Url.DecodeFromChars(segments[0]));
        Check(header.RootElement.GetProperty("alg").GetString()=="dir"&&header.RootElement.GetProperty("enc").GetString()=="A256GCM","JWE algorithm");
        byte[] cipher=Base64Url.DecodeFromChars(segments[3]),result=new byte[cipher.Length];
        using var aes=new AesGcm(key,16);
        aes.Decrypt(Base64Url.DecodeFromChars(segments[2]),cipher,Base64Url.DecodeFromChars(segments[4]),result,Encoding.ASCII.GetBytes(segments[0]));
        return result;
    }
    static Exception Nested(string text)
    {
        try{throw new InvalidDataException(text,new HttpRequestException(text,new SocketException((int)SocketError.ConnectionReset)));}
        catch(Exception ex){return ex;}
    }
    internal static async Task Run(string? evidence=null)
    {
        string root=Directory.CreateTempSubdirectory("aether-diagnosis-").FullName;
        try
        {
            if(evidence!=null)Directory.CreateDirectory(evidence);
            string marker="SYNTHETIC-"+Guid.NewGuid().ToString("N");
            string address="https"+"://"+marker+":"+marker+"@"+"192.168."+"1.5/live/"+marker+"/"+marker+"/clip.m3u8?token="+marker;
            string noise=$"{address}\r\nCookie: {marker}; Authorization: Bearer {marker}\r\nX-Key: {marker}\n"+
                Uri.EscapeDataString(address)+@"\profile\"+marker+"\r\n-----BEGIN "+"PRIVATE KEY-----\n"+marker;
            var input=Diagnosis.Input(address);
            Check(input==("HTTPS","HLS"),"input hint");
            Check(Diagnosis.Problem(null,Nested(noise))==DiagnosticKind.Disconnected,"nested socket");
            Check(Diagnosis.Problem(null,new TimeoutException(noise))==DiagnosticKind.Timeout,"timeout");
            Diagnosis.Open(root);
            var journal=Diagnosis.Journal;
            await journal.Flush();
            journal.SetRecording(true);
            Check(Diagnosis.Description("Bild schwarz "+noise)=="bild schwarz","description allowlist");
            using(var message=new HttpResponseMessage(HttpStatusCode.Redirect){RequestMessage=new HttpRequestMessage(HttpMethod.Get,address)})
            {
                message.Headers.Location=new Uri(address);
                message.Headers.TryAddWithoutValidation("Set-Cookie","id="+marker);
                new Delivery().Response(message,2);
            }
            Check(journal.Recent().Last() is {Code:302,Attempt:2},"redirect event");
            journal.SetRecording(false);
            var cases=new (string Test,string? Fault,DiagnosticKind Expected,int Code,int Frames,int Channels)[]{
                ("AudioWithoutVideo","decodeFail",DiagnosticKind.DecoderFailed,-13,0,2),
                ("VideoWithoutAudio","audioFail",DiagnosticKind.AudioFailed,-14,123,0),
                ("ProviderUnavailable","dnsFail",DiagnosticKind.DnsFailed,11001,0,0),
                ("NetworkLost","disconnected",DiagnosticKind.Disconnected,10054,72,2),
                ("InvalidStream","noData",DiagnosticKind.StreamInvalid,-16,0,0),
                ("DecoderExited","workerLost",DiagnosticKind.WorkerExited,unchecked((int)0xc0000005),23,2),
                ("Renderer","renderFail",DiagnosticKind.RendererFailed,-15,0,2),
                ("Update",null,DiagnosticKind.UpdateFailed,-1,0,0),
                ("Source",null,DiagnosticKind.ImportFailed,-1,0,0)};
            foreach(var scenario in cases)
            {
                string Get(string name)=>name switch{
                    "aether-frames"=>scenario.Frames.ToString(),"audio-params/channel-count"=>scenario.Channels.ToString(),
                    "width"=>"1920","height"=>"1080","current-vo"=>"DXGI","audio-codec-name"=>"aac",
                    "video-format"=>"h264","aether-color"=>"BT.709 · "+noise,_=>noise};
                journal.BeginPlayback();
                journal.SetRecording(true);
                int start=journal.Recent().Length-1;
                journal.Add(DiagnosticKind.Sample,ms:1900,get:Get);
                var actual=scenario.Fault==null?scenario.Expected:Diagnosis.Problem(scenario.Fault);
                journal.Add(actual,Nested(noise),scenario.Code,2100,1,Get);
                journal.SetRecording(false);
                var events=journal.Recent()[start..];
                var snapshot=Diagnosis.Playback(Get);
                Check(snapshot["video-format"]=="h264"&&snapshot["audio-codec-name"]=="aac","valid metrics preserved");
                var archive=DiagnosticArchive.Create("Simulation · "+scenario.Test,new{input.Scheme,input.Hint,Playback=snapshot},events);
                var bytes=archive.Export();
                using(var zip=new ZipArchive(new MemoryStream(bytes)))
                {
                    Check(zip.Entries.Count==3,"archive members");
                    foreach(var file in zip.Entries)
                    {
                        using var reader=new StreamReader(file.Open());
                        string text=await reader.ReadToEndAsync();
                        Check(!text.Contains(marker)&&!text.Contains("192.168.")&&!text.Contains("Cookie")&&!text.Contains("PRIVATE KEY")&&!text.Contains("Authorization")&&!text.Contains("token="),"data minimisation");
                        Check(text==file.Name switch{"Summary.txt"=>archive.Summary,"Diagnosis.json"=>archive.Json,"Timeline.jsonl"=>archive.Timeline,_=>null},"preview equality");
                        if(file.Name!="Diagnosis.json")continue;
                        using var json=JsonDocument.Parse(text);
                        Check(json.RootElement.GetProperty("Version").GetString()==BuildNumber.Current.Label&&
                            json.RootElement.GetProperty("Build").GetGuid()==typeof(DiagnosticChecks).Assembly.ManifestModule.ModuleVersionId,"build identity");
                        var sequence=json.RootElement.GetProperty("Events").Deserialize<DiagnosticEvent[]>()!;
                        var issue=sequence.Single(x=>x.Kind==scenario.Expected);
                        Check(issue.Code==scenario.Code&&issue.Frames==scenario.Frames&&issue.Channels==scenario.Channels&&issue.Stack.Length>0,"root cause details");
                        Check(sequence.Select(x=>x.Event).Distinct().Count()==4&&sequence.Select(x=>x.Session).Distinct().Count()==1&&sequence.Select(x=>x.Correlation).Distinct().Count()==1,"identifiers");
                    }
                }
                if(evidence!=null)await File.WriteAllBytesAsync(Path.Combine(evidence,"Simulation-"+scenario.Test+".zip"),bytes);
                Console.WriteLine($"PASS simulated {scenario.Test} · {scenario.Expected} · exact preview · no marker");
                byte[] key=RandomNumberGenerator.GetBytes(32);
                try
                {
                    var protectedData=archive.Export(key);
                    using var clear=new ZipArchive(new MemoryStream(Unwrap(protectedData,key)));
                    Check(clear.Entries.Count==3,"JWE decryption");
                    key[0]^=1;
                    try{Unwrap(protectedData,key);throw new InvalidDataException("wrong key accepted");}
                    catch(AuthenticationTagMismatchException){}
                }
                finally{CryptographicOperations.ZeroMemory(key);}
            }
            await journal.Flush();
            string path=Path.Combine(root,"Diagnostics","timeline.jsonl");
            Check(!journal.StorageFailed&&!File.ReadAllText(path).Contains(marker),"disk redaction");
            journal.Retention(0);
            for(int i=0;i<350;i++)journal.Add(DiagnosticKind.Sample,code:i);
            await journal.Flush();
            Check(new FileInfo(path).Length<=65536&&File.ReadLines(path).Count()<350,"rotation limit");
            var last=journal.Recent().Last();
            File.AppendAllText(path,"\n"+noise+"\n"+JsonSerializer.Serialize(last with{Utc=DateTimeOffset.UtcNow.AddDays(-3)})+"\n");
            var reload=new DiagnosticJournal(root);
            await reload.Flush();
            Check(reload.Days==1&&reload.Recent().All(x=>x.Utc>=DateTimeOffset.UtcNow.AddDays(-1))&&reload.Recent().Last().Code==349,"retention after restart");
            Console.WriteLine("PASS nested errors, encoded URLs, fake secrets, redirects, JWE roundtrip, wrong key, disk rotation, malformed records and retention");
        }
        finally{Directory.Delete(root,true);}
    }
}
