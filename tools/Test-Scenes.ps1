# Offline: use the real rules and command dispatcher with in-memory settings and
# fake targets. No desktop, hardware, foreground process or hotkey registration.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'research\abox-scenes'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$test = @'
using System;
using System.Collections.Generic;
using System.Linq;
using AWall;

namespace AWall {
 static class AppSettings {
  internal static readonly Dictionary<string,string> Data=new Dictionary<string,string>();
  public static string Get(string key){string value;return Data.TryGetValue(key,out value)?value:null;}
  public static void Set(string key,string value){Data[key]=value;}
 }
}

class SceneTests {
 static int checks;
 static void Check(bool value,string label) {
  if(!value)throw new Exception("Scene test failed: "+label);
  checks++;
 }
 static void Options() {
  Check(SceneRule.Ids.SequenceEqual(new[]{"daily","gaming","cinema","focus"}),"scene ids");
  Check(SceneRule.Names.Length==SceneRule.Ids.Length,"labels");
  for(int i=0;i<SceneRule.Ids.Length;i++) {
   var r=SceneRule.Default(i);
   Check(r.Validate()==null && r.Summary().Length>0 && !r.Hotkey && r.At=="" && r.Process=="","opt-in default "+i);
   Check(r.Fan==0 && r.Light==0 && !r.Brightness.HasValue,"default hardware unchanged "+i);
  }
  Check(new SceneRule().Validate()!=null,"empty action");
  foreach(var r in new[]{
   new SceneRule{Wall=-1},new SceneRule{Wall=4},new SceneRule{Icons=-1},new SceneRule{Icons=3},
   new SceneRule{Light=-1},new SceneRule{Light=3},new SceneRule{Fan=-1},new SceneRule{Fan=6},
   new SceneRule{Brightness=-1},new SceneRule{Brightness=101},new SceneRule{Brightness=50,Display=0},
   new SceneRule{Brightness=50,Display=33},new SceneRule{Light=2,Color="12345"},
   new SceneRule{Light=2,Color="1234567"},new SceneRule{Light=2,Color="12345Z"},new SceneRule{Light=2,Color=null},
   new SceneRule{Light=2,Color="##112233"}
  })Check(r.Validate()!=null,"invalid action or parameter");
  Check(new SceneRule{Brightness=0,Display=1}.Validate()==null && new SceneRule{Brightness=100,Display=32}.Validate()==null,"brightness limits");
  var normalized=new SceneRule{Light=2,Color=" #abC91d "};
  Check(normalized.Validate()==null && normalized.Color=="ABC91D","RGB normalization");
 }
 static void Triggers() {
  var day=new DateTime(2028,2,29,0,0,0);
  var r=new SceneRule{Wall=1,At=" 00:00 ",Process=" NotePad.EXE "};
  Check(r.Validate()==null && r.At=="00:00" && r.Process=="NotePad","normalize trigger fields");
  Check(r.Due(day,day.AddMinutes(-1)) && r.Due(day.AddSeconds(59),DateTime.MinValue),"midnight and last second");
  Check(!r.Due(day.AddMinutes(1),DateTime.MinValue) && !r.Due(day.AddTicks(-1),DateTime.MinValue),"outside minute");
  Check(!r.Due(day.AddSeconds(59),day) && r.Due(day.AddDays(1),day),"at most once per date");
  r.At="23:59";
  Check(r.Validate()==null && r.Due(day.AddTicks(-1),DateTime.MinValue),"last minute");
  Check(r.Entered("explorer","notepad") && r.Entered(null,"NOTEPAD"),"enter process");
  Check(!r.Entered("Notepad","NOTEPAD") && !r.Entered("NotePad",null) && !r.Entered("other","notepadPlus"),"no repeat or substring");
  r.At="";r.Process="";
  Check(!r.Due(day,DateTime.MinValue) && !r.Entered("other",""),"disabled triggers");
  foreach(string at in new[]{"24:00","25:00","7:00","07:3","18:60","09:10:01","now"})
   Check(new SceneRule{Wall=1,At=at}.Validate()!=null,"bad clock "+at);
  foreach(string name in new[]{@"D:\app.exe","a/b","*.exe","calc & other","x|y",".exe"," .EXE ",new string('x',101)})
   Check(new SceneRule{Wall=1,Process=name}.Validate()!=null,"bad process "+name);
  Check(new SceneRule{Wall=1,Process="\u7F16\u8F91\u5668 (Beta) 2.exe"}.Validate()==null,"unicode process");
  for(int i=0;i<4;i++)Check(SceneTriggers.Index(new IntPtr(0x4b10+i))==i,"hotkey index "+i);
  Check(SceneTriggers.Index(new IntPtr(0x4b0f))<0 && SceneTriggers.Index(new IntPtr(0x4b14))>=4,"out-of-range hotkeys");
  Check(!SceneTriggers.Bind(IntPtr.Zero,0),"zero window cannot register");
 }
 static void Persistence() {
  var r=new SceneRule{Wall=3,Icons=2,Light=2,Fan=4,Color="ee1199",At="21:33",Process="\u6D4B\u8BD5.exe",Hotkey=true,Brightness=0,Display=2};
  Check(r.Validate()==null,"round-trip fixture");r.Save(1);
  Check(AppSettings.Data.Count==1 && AppSettings.Data.ContainsKey("scene.gaming"),"per-scene settings");
  var restored=SceneRule.Load(1);
  Check(restored.Summary()==r.Summary() && restored.Hotkey && restored.Process=="\u6D4B\u8BD5" && restored.At=="21:33" &&
        restored.Display==2 && restored.Brightness==0 && restored.Color=="EE1199","JSON round-trip");
  Check(SceneRule.Load(0).Summary()==SceneRule.Default(0).Summary(),"independent missing key");
  AppSettings.Set("scene.gaming","{\"Light\":2,\"Color\":\"#feAaBc\",\"Process\":\"Editor.exe\",\"At\":null}");
  restored=SceneRule.Load(1);
  Check(restored.Light==2 && restored.Color=="FEAABC" && restored.At=="" && restored.Process=="Editor" &&
        !restored.Hotkey && !restored.Brightness.HasValue,"legacy partial JSON");
  foreach(string bad in new[]{"","{","null","[]","{}","{\"Wall\":-1}","{\"Fan\":12}","{\"At\":\"35:00\",\"Icons\":1}",
       "{\"Brightness\":101}","{\"Wall\":\"oops\"}","{\"Wall\":9999999999999}","{\"Light\":2,\"Color\":null}"}) {
   AppSettings.Set("scene.gaming",bad);
   var fallback=SceneRule.Load(1);
   Check(fallback.Summary()==SceneRule.Default(1).Summary() && !fallback.Hotkey && fallback.At=="","invalid JSON fallback "+bad);
  }
 }
 static void Dispatch() {
  var bus=new CommandBus();var calls=new List<string>();
  string fail=null,crash=null;
  int events=0;
  bus.Executed+=delegate{events++;};
  string[] allowed={"wallpaper.resume","wallpaper.pause","wallpaper.next","desktop.icons","lighting.off","lighting.color","fan.profile","monitor.brightness"};
  foreach(string action in allowed) {
   string name=action;
   bus.Register(name,name,name,delegate(CommandArgs args) {
    calls.Add(name+String.Concat(args.ToDictionary().OrderBy(pair=>pair.Key).Select(pair=>" "+pair.Key+"="+pair.Value)));
    if(name==crash)throw new InvalidOperationException("simulated error");
    return name==fail?CommandResult.Fail("rejected"):CommandResult.Success("ran "+name);
   });
  }
  string[] fan={"","bios","silent","balanced","performance","custom"};
  for(int w=0;w<4;w++)for(int icon=0;icon<3;icon++)for(int light=0;light<3;light++)for(int f=0;f<fan.Length;f++) {
   var rule=new SceneRule{Wall=w,Icons=icon,Light=light,Fan=f,Color="1122AA",Brightness=56,Display=3};
   Check(rule.Validate()==null,"valid combination");
   var expected=new List<string>();
   if(w!=0)expected.Add(allowed[w-1]);
   if(icon!=0)expected.Add("desktop.icons visible="+(icon==1?"on":"off"));
   if(light!=0)expected.Add(light==1?"lighting.off":"lighting.color color=1122AA");
   if(f!=0)expected.Add("fan.profile name="+fan[f]);
   expected.Add("monitor.brightness display=3 value=56");
   calls.Clear();events=0;
   var preview=rule.Apply(bus,false,true);
   Check(preview.Ok && preview.Message==rule.Summary() && !calls.Any() && events==0,"preview has no side effects");
   Check(((IEnumerable<string>)preview.Data).SequenceEqual(expected.Select(s=>s.Split(' ')[0])),"preview action list");
   var result=rule.Apply(bus,true,false);
   Check(result.Ok && events==expected.Count && calls.SequenceEqual(expected),"action order and parameters");
  }
  var mixed=new SceneRule{Wall=2,Icons=2,Light=1,Fan=3,Brightness=0};
  fail="lighting.off";crash="fan.profile";calls.Clear();
  var failed=mixed.Apply(bus,true,false);
  Check(!failed.Ok && failed.Message.Contains("rejected") && failed.Message.Contains("simulated error"),"errors propagate");
  Check(calls.Count==5 && calls.Last()=="monitor.brightness display=1 value=0","other actions continue");
  fail=null;crash=null;calls.Clear();
  Check(!new SceneRule{Wall=2}.Apply(bus,false,false).Ok && calls.Count==0,"nothing to run without wallpaper");
  Check(mixed.Apply(bus,false,false).Ok && calls.Count==4 && calls[0]=="desktop.icons visible=off","skip absent wallpaper");
  Check(!mixed.Apply(new CommandBus(),true,false).Ok,"missing commands");
 }
 public static int Main() {
  try {
   Options();Triggers();Persistence();Dispatch();
   Console.WriteLine("PASS: {0} checks, 216 scene combinations, schedules, process edges, hotkey IDs, JSON, dry runs and failures.",checks);
   return 0;
  } catch(Exception e){Console.Error.WriteLine(e);return 1;}
 }
}
'@
$source = Join-Path $out 'SceneTests.cs'
$binary = Join-Path $out 'SceneTests.exe'
Set-Content -LiteralPath $source -Value $test -Encoding UTF8
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /main:SceneTests /reference:System.Web.Extensions.dll /out:"$binary" "$source" "$root\src\Features\Automation\SceneRule.cs" "$root\src\Platform\SceneTriggers.cs" "$root\src\Core\Commands\CommandBus.cs"
if ($LASTEXITCODE -ne 0) { throw 'Scene test compile failed' }
& $binary
if ($LASTEXITCODE -ne 0) { throw 'Scene tests failed' }
