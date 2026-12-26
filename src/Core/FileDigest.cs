using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace AWall {
internal static class FileDigest {
 internal static string Sha256(string path,CancellationToken cancellation,IProgress<int> progress) {
  cancellation.ThrowIfCancellationRequested();
  using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
  using(var sha=SHA256.Create()) {
   byte[] block=new byte[(int)Math.Max(1,Math.Min(file.Length,1024*1024))];int count,reported=-1;
   long length=file.Length;
   while((count=file.Read(block,0,block.Length))>0) {
    cancellation.ThrowIfCancellationRequested();
    sha.TransformBlock(block,0,count,null,0);
    int percent=length==0?0:(int)(file.Position*100.0/length);
    if(percent!=reported){if(progress!=null)progress.Report(percent);reported=percent;}
   }
   cancellation.ThrowIfCancellationRequested();
   sha.TransformFinalBlock(block,0,0);
   return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
  }
 }
}
}
