using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AWall {
// Quantize a small sample into RGB bins. Give colorful regions more weight than
// neutral backgrounds, then average only the pixels in the winning bin.
internal static class WallpaperPalette {
 internal static int DominantColor(string file) {
  var image=Item.LoadImage(file,80);
  if(image==null || image.PixelHeight>4096)throw new InvalidDataException("无法从这张壁纸中提取主色。");
  var source=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
  int stride=source.PixelWidth*4;
  byte[] pixels=new byte[stride*source.PixelHeight];
  source.CopyPixels(pixels,stride,0);
  int[] scores=new int[512],red=new int[512],green=new int[512],blue=new int[512],counts=new int[512];
  int best=0;
  for(int i=0;i<pixels.Length;i+=4){
   if(pixels[i+3]<128)continue;
   int b=pixels[i],g=pixels[i+1],r=pixels[i+2];
   int hi=Math.Max(r,Math.Max(b,g)),lo=Math.Min(r,Math.Min(b,g));
   int key=((r>>5)<<6)|((g>>5)<<3)|(b>>5);
   scores[key]+=hi<25?1:12+hi-lo;
   red[key]+=r;green[key]+=g;blue[key]+=b;counts[key]++;
   if(scores[key]>scores[best])best=key;
  }
  int n=counts[best];
  if(n==0)throw new InvalidDataException("壁纸中没有可取色的像素。");
  return ((red[best]/n)<<16)|((green[best]/n)<<8)|(blue[best]/n);
 }
}
}
