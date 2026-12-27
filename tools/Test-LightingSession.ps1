# Without -Apply, this opens a read-only handle and does not send any feature
# reports. -Apply selects one dim static color for 1.2 s, then verifies restore.
# Zone 0 covers all four headers, 1-3 select JARGB, 4 selects EZ Conn.
[CmdletBinding()]
param(
    [switch]$Apply,
    [ValidateRange(0,4)][int]$Zone = 1
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Get-Content -LiteralPath "$root\src\Features\Lighting\LightingSession.cs" -Encoding UTF8 -Raw
$source += Get-Content -LiteralPath "$root\src\Platform\Hardware\ControlBoard.cs" -Encoding UTF8 -Raw
$source += Get-Content -LiteralPath "$root\src\Platform\Lighting\LightHid.cs" -Encoding UTF8 -Raw
$source += [Environment]::NewLine + 'namespace AWall {' + [Environment]::NewLine
$source += (Get-Content -LiteralPath "$root\src\Platform\Lighting\MsiLightPort.cs" -Encoding UTF8 -Raw).Replace('namespace AWall {', '')
$source += @'

namespace AWall {
public static class LightingSessionProbe {
 static byte[] Snapshot(ILightingPort port) {
  var bytes=port.Read();
  MsiLightReport.Validate(bytes);
  if(bytes[MsiLightReport.Store]!=0)throw new InvalidDataException("Unexpected Store flag. No flash writes allowed.");
  return bytes;
 }
 static void Expect(ILightingPort port,byte[] expected,string stage) {
  var actual=Snapshot(port);
  for(int i=0;i<actual.Length;i++)
   if(actual[i]!=expected[i])throw new InvalidDataException(stage+": unexpected byte "+i);
 }
 static void Restore(LightingSession session,ILightingPort port,byte[] original) {
  // A transient USB error can follow a successful write. Restore() always
  // compares the current report before attempting any replacement, even on retry.
  for(int attempt=0;;attempt++) {
   try {session.Restore();break;}
   catch(InvalidOperationException){throw;} // competing state: never take it over
   catch(InvalidDataException){throw;}
   catch(Exception){if(attempt>=2)throw;Thread.Sleep(70);}
  }
  Thread.Sleep(100);
  Expect(port,original,"final restore");
 }
 static string Verify(ILightingPort port,byte[] original,int zone) {
  const int brightness=1,mode=2;
  int color=0x4090BC;
  var next=MsiLightReport.Change(original,zone,mode,color,brightness);
  if(next.SequenceEqual(original)) {
   color=0xC08040;
   next=MsiLightReport.Change(original,zone,mode,color,brightness);
  }
  var session=new LightingSession(port);
  session.Enable(original);
  Expect(port,original,"preflight");
  Exception failed=null;
  try {
   session.Apply(zone,mode,color,brightness);
   Thread.Sleep(1200);
   Expect(port,next,"temporary state");
  } catch(Exception e){failed=e;}
  finally {
   try {Restore(session,port,original);}
   catch(Exception e) {
    throw new InvalidOperationException("RESTORE NOT VERIFIED: "+e.Message+
     (failed==null?"":"; test: "+failed.Message),e);
   }
  }
  if(failed!=null)throw new InvalidOperationException("Test failed; original verified: "+failed.Message,failed);
  return "PASS: steady #"+color.ToString("X6")+", brightness 1/5, zone "+zone+
   "; temporary and restored reports matched all 290 bytes. Store=0.";
 }
 public static string Run(bool apply,int zone,string backup) {
  var device=MsiLightPort.Detect();
  var original=Snapshot(device);
  Thread.Sleep(120);
  Expect(device,original,"stability");
  string[] conflicts=MsiLightPort.Conflicts();
  var modes=String.Join(",",Enumerable.Range(0,4).Select(i=>original[1+i*16].ToString()).ToArray());
  string info="MSI HID 0x50: 290 bytes stable, Store=0, modes="+modes+
   "; detected lighting software: "+(conflicts.Length==0?"none":String.Join(", ",conflicts));
  if(!apply)return "READ ONLY: "+info;
  using(var writer=device.ForVerification()) {
   Expect(writer,original,"before activation");
   using(var file=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    file.Write(original,0,original.Length);file.Flush(true);
   }
   string result=Verify(writer,original,zone);
   return info+Environment.NewLine+result;
  }
 }
}
}
'@
Add-Type -TypeDefinition $source -Language CSharp -ReferencedAssemblies 'System.Core.dll','System.Management.dll','System.dll'
try {
    $backup = ''
    if ($Apply) {
        $folder = Join-Path $root 'test-artifacts\abox'
        [void][IO.Directory]::CreateDirectory($folder)
        $backup = Join-Path $folder ('lighting-before-' + [Guid]::NewGuid().ToString('N') + '.bin')
        Write-Output "Original report backup: $backup"
    }
    [AWall.LightingSessionProbe]::Run($Apply.IsPresent, $Zone, $backup)
} catch {
    $message = $_.Exception.Message
    if ($_.Exception.InnerException) { $message = $_.Exception.InnerException.Message }
    throw "Lighting verification failed. $message"
}
