using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AWall {
// Metadata only. Sample paths are descriptive, never opened or resolved by the catalog.
internal sealed class DiagnosticCatalog {
 public sealed class Feature {
  public string id {get;set;}
  public string title {get;set;}
  public string group {get;set;}
  public string[] samples {get;set;}
  public string grade {get;set;}
  public string evidence {get;set;}
  public string check {get;set;}
  public Dictionary<string,string> refs {get;set;}
 }
 public sealed class Sample {
  public string id {get;set;}
  public string rel {get;set;}
  public string name {get;set;}
  public string file {get;set;}
  public string product {get;set;}
  public string arch {get;set;}
  public long len {get;set;}
  public string sha256 {get;set;}
  public override string ToString(){
   return rel+"\r\n"+(String.IsNullOrWhiteSpace(name)?"":name+"   ·   ")+
    Known(arch)+"   ·   "+len+" B\r\n文件版本  "+Known(file)+"    产品版本  "+Known(product)+"\r\nSHA-256  "+sha256;
  }
 }
 public string bundle {get;set;}
 public string date {get;set;}
 public Feature[] features {get;set;}
 public Sample[] samples {get;set;}
 static readonly Lazy<DiagnosticCatalog> current=new Lazy<DiagnosticCatalog>(Load);
 public static DiagnosticCatalog Current {get{return current.Value;}}
 public static string Known(string value){return String.IsNullOrWhiteSpace(value)?"未知":value;}
 static DiagnosticCatalog Load(){
  using(var reader=new StreamReader(typeof(DiagnosticCatalog).Assembly.GetManifestResourceStream("ABox.Sources.json")))
   return new JavaScriptSerializer().Deserialize<DiagnosticCatalog>(reader.ReadToEnd());
 }
 public IEnumerable<Sample> Sources(Feature f){return f.samples.Select(id=>samples.Single(s=>s.id==id));}
 public string Describe(Feature f){
  var result=new StringBuilder(bundle+"   ·   "+date+"   ·   "+f.grade+"\r\n");
  result.AppendLine("以下版本和位置仅对应原样本。ABox 独立实现，未包含这些工具。").AppendLine();
  foreach(var s in Sources(f))result.AppendLine(s.ToString()).AppendLine();
  result.AppendLine(f.evidence).AppendLine();
  foreach(var link in f.refs)result.AppendLine(link.Key+"  "+link.Value);
  result.AppendLine().AppendLine("报告验收条件").Append(f.check);
  return result.ToString();
 }
}
}
