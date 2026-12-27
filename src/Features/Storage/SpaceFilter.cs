using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace AWall {
// Filename alternatives are ORed. Size, age, tags and exclusions narrow that set.
internal sealed class SpaceFilter {
 internal static readonly string[] Colors={"","red","yellow","green","blue"};
 readonly List<Func<DiskEntry,bool>> names=new List<Func<DiskEntry,bool>>();
 readonly List<Func<DiskEntry,bool>> rules=new List<Func<DiskEntry,bool>>();
 internal bool Active {get{return names.Count+rules.Count!=0;}}
 internal bool UsesTags {get;private set;}
 internal SpaceFilter(string expression,Dictionary<string,int> tags,DateTime now){
  foreach(string piece in expression.Split(new[]{' ',';','；','\t'},StringSplitOptions.RemoveEmptyEntries)){
   bool exclude=piece.StartsWith("|",StringComparison.Ordinal);
   string term=exclude?piece.Substring(1):piece;
   if(term.Length==0)throw new FormatException("请在 | 后输入要排除的条件。");
   Func<DiskEntry,bool> match;
   if(term[0]==':'){
    int color=Array.IndexOf(Colors,term.Substring(1).ToLowerInvariant());
    if(color<=0&&!term.Equals(":all",StringComparison.OrdinalIgnoreCase))throw new FormatException("标记可用 :red、:yellow、:green、:blue 或 :all。");
    UsesTags=true;
    match=file=>{int tag;return tags.TryGetValue(file.FullName,out tag)&&(color<0||tag==color);};
   }else if(term[0]=='>'||term[0]=='<'){
    var test=Regex.Match(term,@"^[<>](\d+(?:\.\d+)?)([a-z]*)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    double value;
    if(!test.Success||!Double.TryParse(test.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value))
     throw new FormatException("大小或时间条件示例：>100MB、<2GB、>30days。");
    string unit=test.Groups[2].Value.ToLowerInvariant();
    bool greater=term[0]=='>';
    int days=unit=="d"||unit=="day"||unit=="days"?1:unit=="month"||unit=="months"?30:
     unit=="y"||unit=="year"||unit=="years"?365:0;
    if(days>0){
     double cutoff=now.Ticks-value*days*TimeSpan.TicksPerDay;
     match=file=>file.WriteTime>0&&(greater?file.WriteTime<cutoff:file.WriteTime>cutoff);
    }else{
     int power=Array.IndexOf(new[]{"b","kb","mb","gb","tb"},unit.Replace("ib","b"));
     if(unit.Length==0)power=0;
     if(power<0)throw new FormatException("大小可用 B、KB、MB、GB、TB，时间可用 days、months、years。");
     double bytes=value*Math.Pow(1024,power);
     match=file=>greater?file.Length>bytes:file.Length<bytes;
    }
   }else{
    bool wildcard=term.IndexOfAny(new[]{'*','?'})>=0;
    match=file=>wildcard?Glob(file.Name,term):file.Name.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0;
    if(!exclude){names.Add(match);continue;}
   }
   if(exclude)rules.Add(file=>!match(file));else rules.Add(match);
  }
 }
 internal bool Accept(DiskEntry file){
  foreach(var rule in rules)if(!rule(file))return false;
  if(names.Count==0)return true;
  foreach(var name in names)if(name(file))return true;
  return false;
 }
 static bool Glob(string name,string pattern){
  int i=0,j=0,star=-1,mark=0;
  while(i<name.Length){
   if(j<pattern.Length&&pattern[j]=='*'){star=j++;mark=i;}
   else if(j<pattern.Length&&(pattern[j]=='?'||Char.ToUpperInvariant(name[i])==Char.ToUpperInvariant(pattern[j]))){i++;j++;}
   else if(star>=0){i=++mark;j=star+1;}
   else return false;
  }
  while(j<pattern.Length&&pattern[j]=='*')j++;
  return j==pattern.Length;
 }
}
}
