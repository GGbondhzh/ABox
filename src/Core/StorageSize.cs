namespace AWall {
internal static class StorageSize {
 static readonly string[] Units={"B","KiB","MiB","GiB","TiB","PiB"};
 internal static string Format(long bytes) {
  if(bytes<0)return "未知";
  double size=bytes;int unit=0;
  while(size>=1024&&unit<Units.Length-1){unit++;size/=1024;}
  return size.ToString("0.##")+" "+Units[unit];
 }
}
}
