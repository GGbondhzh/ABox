using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace AWall {
// Four read cells followed by the corresponding write cells. Each score comes from one complete round.
internal sealed class DiskBenchmark {
 internal sealed class Workload {
  public readonly int KiB,Depth,Threads;
  public Workload(int kib,int depth,int threads){KiB=kib;Depth=depth;Threads=threads;}
  public bool Random {get{return KiB==4;}}
  public string Kind {get{return Random?"RND4K":KiB==1024?"SEQ1M":"SEQ128K";}}
  public string Queue {get{return "Q"+Depth+"T"+Threads;}}
  public string Description {get{return (Random?"随机":"顺序")+"  ·  "+KiB+" KiB  ·  队列深度 "+Depth+"  ·  "+Threads+" 线程";}}
 }
 public static readonly Workload[] Standard={new Workload(1024,8,1),new Workload(1024,1,1),new Workload(4,32,1),new Workload(4,1,1)};
 public static readonly Workload[] Nvme={Standard[0],new Workload(128,32,1),new Workload(4,32,16),Standard[3]};
 public static readonly string[] Units={"MB/s","GB/s","IOPS","μs"};
 public static readonly int[] Sizes=Enumerable.Range(4,13).Select(n=>1<<n).ToArray();
 public static readonly int[] Durations={1,3,5,10};
 public static readonly int[] Intervals={0,1,5,10,30};
 public static string Size(int mib){return mib>=1024?(mib/1024)+" GiB":mib+" MiB";}
 public static string Label(Workload work,int cell){
  return work.Kind+" "+work.Queue+" "+(cell<4?"读取":"写入");
 }
 internal sealed class Round {
  public int Cell,Number;
  public double MBps,Iops,Latency;
  public double Value(int unit){
   switch(unit){case 1:return MBps/1000;case 2:return Iops;case 3:return Latency;default:return MBps;}
  }
  public string Display(int unit){return Value(unit).ToString(unit==2?"0":unit==1?"0.000":"0.00",CultureInfo.InvariantCulture);}
  public string Summary {get{return Display(0)+" MB/s    "+Display(2)+" IOPS    平均延迟 "+Display(3)+" μs";}}
 }
 internal sealed class Step {
  public int Cell;
  public string Message;
  public double Fraction;
  public Round Result;
 }
 public readonly BenchVolume Target;
 public readonly Workload[] Profile;
 public readonly int Count,MiB,Seconds,Interval;
 public readonly int[] Cells;
 public DiskBenchmark(BenchVolume volume,bool nvme,int count,int mib,int seconds,int interval,int[] cells){
  if(volume==null||count<1||count>9||!Sizes.Contains(mib)||!Durations.Contains(seconds)||!Intervals.Contains(interval)||
    cells==null||cells.Length==0||cells.Any(c=>c<0||c>=8)||cells.Distinct().Count()!=cells.Length)
   throw new ArgumentException("请检查测试卷和测速参数。");
  Target=volume;Profile=nvme?Nvme:Standard;Count=count;MiB=mib;Seconds=seconds;Interval=interval;Cells=cells.ToArray();
 }
 public string Confirmation(){
  int perTest=(Count+1)*Seconds,writeTime=Cells.Count(c=>c>=4)*perTest;
  int time=Cells.Length*perTest+(Cells.Length-1)*Interval;
  return Target+"    "+(Cells.Length==8?"全部读写":String.Join("、",Cells.Select(c=>Label(Profile[c%4],c))))+
   "\n\n将新建并写满 "+Size(MiB)+" 临时文件，结束或停止后自动删除。"+
   (writeTime==0?"\n本次只测读取，准备文件仍会写盘。":"\n含预热共写入 "+writeTime+" 秒。累计写入量可能远大于文件大小。")+
   "\n每项先预热 "+Seconds+" 秒，再测 "+Count+" 轮。预计至少 "+time+" 秒。\n\n开始测速？";
 }
 public void Run(CancellationToken token,IProgress<Step> progress){
  token.ThrowIfCancellationRequested();
  using(var file=Target.Create(MiB)){
   file.Prepare(token,percent=>progress.Report(new Step{Cell=-1,Message="准备 "+Size(MiB)+" 测试文件   "+percent+"%",Fraction=0.05*percent/100}));
   MeasureSeries(token,progress,(work,write)=>file.Measure(work.KiB*1024,work.Depth,work.Threads,work.Random,write,Seconds*1000,token));
  }
 }
 internal void MeasureSeries(CancellationToken token,IProgress<Step> progress,Func<Workload,bool,DiskBenchFile.Sample> measure){
   int steps=Cells.Length*(Count+1),completed=0;
   Func<double> fraction=()=>0.05+0.95*((double)completed/steps);
   foreach(int cell in Cells){
    var work=Profile[cell%4];
    string title=Label(work,cell);
    if(completed>0)for(int wait=Interval;wait>0;wait--){
     progress.Report(new Step{Cell=-1,Message="下一项  "+title+"   ·   等待 "+wait+" 秒",Fraction=fraction()});
     if(token.WaitHandle.WaitOne(1000))token.ThrowIfCancellationRequested();
    }
    for(int i=0;i<=Count;i++){
     token.ThrowIfCancellationRequested();
     string status=title+"   ·   "+(i==0?"预热":"第 "+i+" / "+Count+" 轮")+"   ·   "+Seconds+" 秒";
     progress.Report(new Step{Cell=cell,Message=status,Fraction=fraction()});
     var sample=measure(work,cell>=4);
     completed++;
     if(i==0)continue;
     var round=new Round{Cell=cell,Number=i,Iops=sample.Iops,MBps=sample.Iops*work.KiB*1024/1e6,Latency=sample.Microseconds};
     progress.Report(new Step{Cell=cell,Message=status,Fraction=fraction(),Result=round});
    }
   }
 }
 public static Round Best(IEnumerable<Round> rounds,int cell){
  return rounds.Where(r=>r.Cell==cell).OrderByDescending(r=>r.MBps).FirstOrDefault();
 }
 public string Summary(IEnumerable<Round> rounds){
  var text=new StringBuilder("ABox   ·   磁盘测速   ·   "+Target.Root);
  text.AppendLine().AppendLine(Size(MiB)+"   ·   "+Count+" 轮   ·   每轮 "+Seconds+" 秒   ·   间隔 "+Interval+" 秒");
  text.AppendLine("无系统缓存，每项预热一次，取吞吐量最高的完整一轮。");
  foreach(var group in rounds.GroupBy(r=>r.Cell).OrderBy(g=>g.Key)){
   var best=Best(group,group.Key);
   text.AppendLine(Label(Profile[group.Key%4],group.Key)+"    "+best.Summary+"    已测 "+group.Count()+" 轮");
  }
  return text.ToString();
 }
 public TestReport Report(IEnumerable<Round> rounds){
  var report=new TestReport();
  foreach(var r in rounds){
   var work=Profile[r.Cell%4];
   report.Runs.Add(new TestReport.Run{
    Conditions="ABox  "+Target.Root+"   "+Label(work,r.Cell)+"   ·   "+Size(MiB)+"   ·   无系统缓存"+
     "\r\n预热 "+Seconds+" s   ·   每轮 "+Seconds+" s   ·   项目间隔 "+Interval+" s   ·   第 "+r.Number+" / "+Count+" 轮",
    Key=TestReport.Key("ABox-IOCP-1",Target.Volume,Label(work,r.Cell),MiB.ToString(),Seconds.ToString(),Interval.ToString(),Count.ToString()),
    Value=r.MBps,Unit="MB/s",Result=r.Summary});
  }
  return report;
 }
}
}
