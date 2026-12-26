using System;
using System.Collections.Generic;

namespace AWall {
internal static class ColorCoverage {
 struct Point {
  public double X,Y;
  public Point(double x,double y){X=x;Y=y;}
 }
 internal static readonly double[] Srgb={.64,.33,.30,.60,.15,.06};
 internal static readonly double[] P3={.68,.32,.265,.69,.15,.06};
 internal static readonly double[] Adobe={.64,.33,.21,.71,.15,.06};
 static double Side(Point a,Point b,Point p){return (b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);}
 static double Area(List<Point> points){
  double area=0;
  for(int i=0;i<points.Count;i++){
   var a=points[i];var b=points[(i+1)%points.Count];
   area+=a.X*b.Y-b.X*a.Y;
  }
  return Math.Abs(area)*.5;
 }
 static List<Point> Triangle(double[] xy){
  return new List<Point>{new Point(xy[0],xy[1]),new Point(xy[2],xy[3]),new Point(xy[4],xy[5])};
 }
 internal static double? Percent(double[] xy,double[] reference){
  if(xy==null||xy.Length!=8||reference==null||reference.Length!=6)return null;
  for(int i=0;i<8;i+=2)if(!(xy[i]>0&&xy[i+1]>0&&xy[i]+xy[i+1]<=1))return null;
  var polygon=Triangle(xy);
  var target=Triangle(reference);
  double denominator=Area(target);
  if(denominator<1e-6||Area(polygon)<1e-6)return null;
  // Sutherland–Hodgman clipping. The reference edges run counterclockwise.
  for(int i=0;i<3&&polygon.Count>0;i++){
   var a=target[i];var b=target[(i+1)%3];
   var clipped=new List<Point>();
   var start=polygon[polygon.Count-1];
   double previous=Side(a,b,start);
   foreach(var end in polygon){
    double current=Side(a,b,end);
    if((previous>=0)!=(current>=0)){
     double t=previous/(previous-current);
     clipped.Add(new Point(start.X+t*(end.X-start.X),start.Y+t*(end.Y-start.Y)));
    }
    if(current>=0)clipped.Add(end);
    start=end;previous=current;
   }
   polygon=clipped;
  }
  return Math.Min(100,100*Area(polygon)/denominator);
 }
}
}
