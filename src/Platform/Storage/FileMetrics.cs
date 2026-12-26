using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AWall {
// Request metadata only. Do not follow the last path component through a reparse point.
internal static class FileMetrics {
 [StructLayout(LayoutKind.Sequential)]
 struct FileInfoNative {
  public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
 }
 [StructLayout(LayoutKind.Sequential)]
 struct StandardInfo {
  public long Allocation,Length;
  public uint Links;
  public byte Deleted,Directory;
 }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
 internal static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
 [DllImport("kernel32.dll")]
 static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative data);
 [DllImport("kernel32.dll")]
 static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out StandardInfo data,uint bytes);
 internal static ulong Inspect(string path,out uint volume,out long allocated) {
  volume=0;allocated=-1;
  using(var h=CreateFile(path,0,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero)){
   if(h.IsInvalid)return 0;
   StandardInfo info;
   if(GetFileInformationByHandleEx(h,1,out info,(uint)Marshal.SizeOf(typeof(StandardInfo))))allocated=info.Allocation;
   FileInfoNative file;
   if(!GetFileInformationByHandle(h,out file))return 0;
   volume=file.Volume;
   return ((ulong)file.IndexHigh<<32)|file.IndexLow;
  }
 }
}

// Optional second source of changes. The cursor is session-scoped just like the index.
// Read only existing NTFS V2 records, and only resolve parents indexed under the chosen root.
internal sealed class ReadOnlyJournal : IDisposable {
 const uint QueryJournal=0x900F4,ReadJournal=0x900BB;
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int inputSize,byte[] output,int outputSize,out int used,IntPtr overlap);
 readonly SafeFileHandle handle;
 readonly uint serial;
 readonly long journalId;
 long cursor;
 readonly byte[] block=new byte[65536];
 internal ReadOnlyJournal(string root) {
  string drive=Path.GetPathRoot(root);
  if(drive.Length!=3||new DriveInfo(drive).DriveFormat!="NTFS")throw new IOException();
  long bytes;uint driveSerial;
  if(FileMetrics.Inspect(root,out serial,out bytes)==0||
     FileMetrics.Inspect(drive,out driveSerial,out bytes)==0||driveSerial!=serial)throw new IOException();
  handle=FileMetrics.CreateFile(@"\\.\"+drive.Substring(0,2),0x80000000,7,IntPtr.Zero,3,0,IntPtr.Zero);
  long first;
  if(handle.IsInvalid||!Query(out journalId,out first,out cursor)){handle.Dispose();throw new IOException();}
 }
 bool Query(out long id,out long first,out long next) {
  int used;id=first=next=0;
  if(!DeviceIoControl(handle,QueryJournal,null,0,block,block.Length,out used,IntPtr.Zero)||used<24)return false;
  id=BitConverter.ToInt64(block,0);first=BitConverter.ToInt64(block,8);next=BitConverter.ToInt64(block,16);
  return true;
 }
 internal static bool Current(uint volume,uint expected,long id,long expectedId,long first,long next,long cursor) {
  return volume==expected&&id==expectedId&&first<=cursor&&cursor<=next;
 }
 internal bool Replay(string root,IDictionary<ulong,string> folders,Action<string> changed) {
  long id,first,next,bytes;uint volume;
  if(FileMetrics.Inspect(root,out volume,out bytes)==0||!Query(out id,out first,out next)||
   !Current(volume,serial,id,journalId,first,next,cursor))return false;
  var input=new byte[40];
  BitConverter.GetBytes(UInt32.MaxValue).CopyTo(input,8);
  BitConverter.GetBytes(journalId).CopyTo(input,32);
  for(int round=0;cursor<next&&round<8;round++){
   BitConverter.GetBytes(cursor).CopyTo(input,0);
   int used;
   if(!DeviceIoControl(handle,ReadJournal,input,input.Length,block,block.Length,out used,IntPtr.Zero)||used<8)return false;
   for(int offset=8;offset<used;){
    if(used-offset<60)return false;
    int length=BitConverter.ToInt32(block,offset);
    if(length<60||length>used-offset||BitConverter.ToUInt16(block,offset+4)!=2)return false;
    string parent;
    if(folders.TryGetValue(BitConverter.ToUInt64(block,offset+16),out parent)){
     int size=BitConverter.ToUInt16(block,offset+56),start=BitConverter.ToUInt16(block,offset+58);
     if(start<60||(size&1)!=0||start+size>length)return false;
     var name=Encoding.Unicode.GetString(block,offset+start,size);
     if(name.Length>0&&name!="."&&name!=".."&&name.IndexOfAny(Path.GetInvalidFileNameChars())<0)
      changed(Path.Combine(parent,name));
    }
    offset+=length;
   }
   long after=BitConverter.ToInt64(block,0);
   if(after<=cursor)return false;
   cursor=after;
  }
  return true;
 }
 public void Dispose(){handle.Dispose();}
}
}
