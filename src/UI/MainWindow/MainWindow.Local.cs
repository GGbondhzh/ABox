using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AWall {
public partial class MainWindow {
 // Keep the toolbar mounted when swapping panes. Each cached pane owns its own scroll position.
 static readonly string[] LocalIds={"hardware","lighting","fans","diagnostics"};
 static readonly string[] LocalLabels={"硬件监控","灯光","风扇","诊断"};
 readonly ContentControl localContent=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
 ListBox localTabs;
 FrameworkElement localPage;
 string localSection=LocalIds[0];

 FrameworkElement ShowLocalSection(int index,FrameworkElement view){
  if(localPage==null){
   localTabs=BoxSegments(LocalLabels,index,i=>GoToPage(LocalIds[i]));
   localTabs.Width=424;
   AutomationProperties.SetName(localTabs,"本机功能");
   localPage=PageLayout("本机",localContent,localTabs);
  }
  localSection=LocalIds[index];
  localTabs.SelectedIndex=index;
  localContent.Content=view;
  return localPage;
 }
}
}
