// Wallpaper Engine import confirmation window (logic in Core/Library/WeImport.cs).
using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AWall {
// The confirmation list. Shares the main window's theme resources.
public sealed class WeImportWindow : Window {
 readonly List<KeyValuePair<CheckBox, WeCandidate>> rows = new List<KeyValuePair<CheckBox, WeCandidate>>();
 public CheckBox CopyAssets;
 public bool ChangeFolder;
 public List<WeCandidate> Chosen { get { return rows.Where(r => r.Key.IsChecked == true).Select(r => r.Value).ToList(); } }

 public WeImportWindow(Window owner, bool dark, string workshop, List<WeCandidate> list, int unsupported, bool offerAssets) {
  Owner = owner; Title = "从 Wallpaper Engine 导入"; Width = 640; Height = 620; MinWidth = 520; MinHeight = 420;
  WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
  Resources.MergedDictionaries.Add(owner.Resources);
  SetResourceReference(BackgroundProperty, "Workspace"); SetResourceReference(ForegroundProperty, "Text");
  FontFamily = owner.FontFamily; FontSize = 13; UseLayoutRounding = true;
  Icon = owner.Icon;
  SourceInitialized += delegate { Theme.TitleBar(new WindowInteropHelper(this).Handle, dark); };

  var grid = new Grid() { Margin = new Thickness(20) };
  foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) grid.RowDefinitions.Add(new RowDefinition() { Height = h });
  Content = grid;

  // Keep the source and selection actions available as the results scroll.
  var head = new DockPanel();
  var change = MakeButton("更换目录", "SoftButton"); change.Click += delegate { ChangeFolder = true; DialogResult = false; };
  DockPanel.SetDock(change, Dock.Right); head.Children.Add(change);
  var src = new StackPanel() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
  src.Children.Add(new TextBlock { Text = "选择素材", FontSize = 20, FontWeight = FontWeights.SemiBold });
  src.Children.Add(Muted(new TextBlock { Text = workshop, TextTrimming = TextTrimming.CharacterEllipsis,
   ToolTip = workshop, Margin = new Thickness(0, 4, 0, 0) }));
  head.Children.Add(src);
  grid.Children.Add(head);

  int fresh = list.Count(x => !x.Duplicate), dup = list.Count - fresh;
  var summary = Muted(new TextBlock { Margin = new Thickness(0, 16, 0, 9), TextWrapping = TextWrapping.Wrap,
   Text = fresh + " 项可导入    ·    " + dup + " 项已在素材库" + (unsupported > 0 ? "    ·    已忽略 " + unsupported + " 项不支持的格式" : "") });
  Grid.SetRow(summary, 1); grid.Children.Add(summary);

  var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(0, 5, 0, 5) };
  card.SetResourceReference(Border.BackgroundProperty, "Card"); card.SetResourceReference(Border.BorderBrushProperty, "CardLine");
  var stack = new StackPanel();
  var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
   HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Style = TryFindResource("SlimScroll") as Style };
  card.Child = scroll; Grid.SetRow(card, 2); grid.Children.Add(card);
  var all = MakeButton("全选", "SoftButton");
  var none = MakeButton("全不选", "SoftButton");
  var ok = MakeButton("导入所选", "PrimaryButton");
  CopyAssets = new CheckBox { IsChecked = offerAssets, Style = TryFindResource("Switch") as Style };
  Action refresh = delegate {
   int count = rows.Count(r => r.Key.IsChecked == true);
   bool assets = offerAssets && CopyAssets.IsChecked == true;
   all.IsEnabled = count < fresh;
   none.IsEnabled = count > 0;
   ok.IsEnabled = count > 0 || assets;
   ok.Content = count > 0 ? "导入 " + count + " 项" : assets ? "仅复制资源" : "导入所选";
  };
  foreach (var c in list) {
   if (stack.Children.Count != 0) {
    var line = new Border { Height = 1, Margin = new Thickness(16, 0, 0, 0) };
    line.SetResourceReference(Border.BackgroundProperty, "Line"); stack.Children.Add(line);
   }
   var label = new DockPanel { Background = Brushes.Transparent, MinHeight = 32 };
   var info = Muted(new TextBlock { Text = c.Duplicate ? "已在素材库" : SizeText(c.Size), FontSize = 12,
    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
   DockPanel.SetDock(info, Dock.Right); label.Children.Add(info);
   label.Children.Add(Badge(c.Type == "video"));
   label.Children.Add(new TextBlock { Text = c.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
   label.ToolTip = c.Title + "（工坊 ID " + c.Id + "）" + (c.Duplicate ? "\n已在素材库中找到 " + c.DuplicateOf : "");
   var check = new CheckBox { IsChecked = !c.Duplicate, IsEnabled = !c.Duplicate, Style = TryFindResource("Switch") as Style };
   AutomationProperties.SetName(check, "导入 " + c.Title);
   AutomationProperties.SetHelpText(check, (c.Type == "video" ? "MP4 " : "PKG ") + info.Text + "，工坊 ID " + c.Id);
   var row = SelectionRow(label, check, refresh);
   row.Margin = new Thickness(16, 7, 16, 7); stack.Children.Add(row);
   rows.Add(new KeyValuePair<CheckBox, WeCandidate>(check, c));
  }
  if (list.Count == 0) stack.Children.Add(Muted(new TextBlock { Text = "未找到 MP4 或 PKG 素材，请更换目录。", Margin = new Thickness(16, 14, 16, 14) }));

  if (offerAssets) {
   var description = new StackPanel { Background = Brushes.Transparent };
   description.Children.Add(new TextBlock { Text = "复制共享资源", FontWeight = FontWeights.SemiBold });
   description.Children.Add(Muted(new TextBlock { Text = "素材库缺少 we-assets，部分 PKG 场景需要这些资源才能正常显示。",
    FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap }));
   AutomationProperties.SetName(CopyAssets, "复制共享资源");
   var assets = SelectionRow(description, CopyAssets, refresh);
   assets.Margin = new Thickness(0, 15, 0, 0); Grid.SetRow(assets, 3); grid.Children.Add(assets);
  }

  var foot = new DockPanel() { Margin = new Thickness(0, 16, 0, 0) };
  all.Click += delegate { foreach (var r in rows) if (r.Key.IsEnabled) r.Key.IsChecked = true; refresh(); };
  none.Click += delegate { foreach (var r in rows) r.Key.IsChecked = false; refresh(); };
  ok.Click += delegate { DialogResult = true; };
  var cancel = MakeButton("取消", "SoftButton"); cancel.IsCancel = true;
  all.Margin = cancel.Margin = new Thickness(0, 0, 10, 0);
  foreach (var b in new[] { all, none }) foot.Children.Add(b);
  var right = new StackPanel() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
  right.Children.Add(cancel); right.Children.Add(ok);
  foot.Children.Add(right);
  Grid.SetRow(foot, 4); grid.Children.Add(foot);
  refresh();
 }

 static DockPanel SelectionRow(Panel label, CheckBox check, Action refresh) {
  var row = new DockPanel();
  check.VerticalAlignment = VerticalAlignment.Center; check.Margin = new Thickness(16, 0, 0, 0);
  DockPanel.SetDock(check, Dock.Right); row.Children.Add(check); row.Children.Add(label);
  if (check.IsEnabled) {
   check.Click += delegate { refresh(); };
   label.Cursor = Cursors.Hand;
   label.MouseLeftButtonUp += delegate { check.Focus(); check.IsChecked = check.IsChecked != true; refresh(); };
  }
  return row;
 }
 Button MakeButton(string text, string style) {
  return new Button { Content = text, Style = TryFindResource(style) as Style, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
 }
 static TextBlock Muted(TextBlock text) { text.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); return text; }
 static Border Badge(bool video) {
  var b = new Border() { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
  b.SetResourceReference(Border.BackgroundProperty, video ? "VideoBack" : "SceneBack");
  var t = new TextBlock() { Text = video ? "MP4" : "PKG", FontSize = 11, FontWeight = FontWeights.SemiBold };
  t.SetResourceReference(TextBlock.ForegroundProperty, video ? "VideoFore" : "SceneFore");
  b.Child = t; return b;
 }
 static string SizeText(long bytes) { return bytes >= 1 << 30 ? (bytes / 1073741824.0).ToString("0.0") + " GB" : (bytes / 1048576.0).ToString("0.0") + " MB"; }
}
}
