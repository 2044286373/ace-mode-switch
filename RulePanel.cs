using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private CancellationTokenSource automaticRules;
        private string ruleStatus;
        private bool ruleWarning, refreshQueued, manualRules;
        private Action notifyRules;

        private void LoadRuleStatus()
        {
            try { ruleStatus=RuleClient.Initialize(); }
            catch (Exception) { ruleStatus="无法打开规则缓存，保留内置规则。"; }
            ruleWarning=ruleStatus!=null;
        }

        private static string RuleError(Exception e)
        {
            if (e is InvalidDataException) return e.Message;
            if (e is TimeoutException || e is WebException)
                return "未能从更新站取回规则，保留当前版本。可稍后重试或导入签名文件。";
            return "无法读取、校验或保存规则，已保留当前版本。请核对文件和数据目录。";
        }

        private void RuleResult(string message,bool warning)
        {
            ruleStatus=message;
            ruleWarning=warning;
            if (notifyRules!=null) notifyRules();
        }

        private async void RefreshAfterRules()
        {
            if (refreshQueued || closed) return;
            refreshQueued=true;
            try
            {
                // Don't discard an open confirmation or mix rule sets in one scan.
                while (!closed && (busy || applying || Window.OwnedWindows.Count>0))
                    await Task.Delay(350);
                if (!closed) await RefreshView();
            }
            finally { refreshQueued=false; }
        }

        private async void AutomaticRuleCheck()
        {
            if (automaticRules!=null || manualRules || closed || !InstallLocation.IsInstalled) return;
            using (var stop=new CancellationTokenSource())
            {
                automaticRules=stop;
                if (notifyRules!=null) notifyRules();
                try
                {
                    bool changed=await Task.Run(()=>RuleClient.Update(null,stop.Token,null));
                    if (!closed && !stop.IsCancellationRequested)
                    {
                        RuleResult((changed ? "规则已自动更新" : "规则已是最新") + "　·　" + DateTime.Now.ToString("MM-dd HH:mm"),false);
                        if (changed) RefreshAfterRules();
                    }
                }
                catch (Exception e)
                {
                    if (!closed && !stop.IsCancellationRequested) RuleResult(RuleError(e),true);
                }
                finally
                {
                    automaticRules=null;
                    if (notifyRules!=null) notifyRules();
                }
            }
        }

        private void AddRulePanel(Window panel,StackPanel content)
        {
            var body=new StackPanel();
            var heading = new DockPanel();
            var actions = new WrapPanel();
            var sync=Command("更新规则",delegate {});
            sync.Name="SyncRules";
            sync.ToolTip="只下载并校验识别规则，无需重新安装软件";
            var import=Command("导入文件",delegate {});
            import.Name="ImportRules";
            import.ToolTip="选择已下载的 rules.txt，导入前会验证签名和版本";
            import.Margin=new Thickness(8,0,0,0);
            actions.Children.Add(sync);
            actions.Children.Add(import);
            var title=Line("组件识别规则",Ink,true);
            title.VerticalAlignment=VerticalAlignment.Center;
            if (panel.Width>=462)
            {
                DockPanel.SetDock(actions,Dock.Right);
                heading.Children.Add(actions);
            }
            heading.Children.Add(title);
            body.Children.Add(heading);
            if (panel.Width<462)
            {
                actions.Margin=new Thickness(0,8,0,0);
                body.Children.Add(actions);
            }
            var revision=Line("",Accent);
            revision.Margin=new Thickness(0,7,0,0);
            body.Children.Add(revision);
            var detail=Line("",Muted);
            detail.Margin=new Thickness(0,3,0,0);
            body.Children.Add(detail);
            var card=new Border {Child=body,CornerRadius=new CornerRadius(9),Padding=new Thickness(14,11,14,12),
                Background=ColorOf("#F4F7F9"),Margin=new Thickness(0,14,0,0)};
            content.Children.Insert(4,card);
            bool local=InstallLocation.IsInstalled;
            CancellationTokenSource operation=null;
            bool ended=false;
            Action show=delegate {
                if (ended) return;
                revision.Text=RuleClient.State;
                import.IsEnabled=local && operation==null;
                sync.IsEnabled=import.IsEnabled && automaticRules==null;
                if (operation!=null) return;
                detail.Foreground=ruleWarning ? Alert : Muted;
                detail.Text=!local ? "请用已安装的主程序保存识别规则。" :
                    automaticRules!=null ? "正在自动检查规则…" :
                    (ruleStatus ?? "只补充疑似组件提示，不修改服务、驱动或启动设置。");
            };
            show();
            notifyRules=show;
            panel.Closed+=delegate {
                ended=true;
                if (notifyRules==show) notifyRules=null;
                if (operation!=null) operation.Cancel();
            };
            Func<string,Task> run=async delegate(string file) {
                if (ended || operation!=null || manualRules || !local || (file==null && automaticRules!=null)) return;
                if (file!=null && automaticRules!=null) automaticRules.Cancel();
                using (var job=new CancellationTokenSource())
                {
                    operation=job;
                    manualRules=true;
                    show();
                    detail.Foreground=Muted;
                    detail.Text=file==null ? "正在下载并验证规则，关闭窗口可取消…" : "正在校验规则文件…";
                    var retry=new Progress<int>(n=>{
                        if (!ended && operation==job)
                            detail.Text="网络暂时不可用，正在重试 " + n + "/" + UpdateClient.RetryLimit + "…";
                    });
                    try
                    {
                        bool changed=await Task.Run(()=>RuleClient.Update(file,job.Token,retry));
                        if (!closed)
                        {
                            RuleResult((changed ? (file==null ? "已更新" : "已导入") + "，关闭窗口后重新扫描" :
                                "已核对，相同版本无需更新") + "　·　" + DateTime.Now.ToString("HH:mm"),false);
                            if (changed) RefreshAfterRules();
                        }
                    }
                    catch (Exception error)
                    {
                        if (!closed && !ended && !job.IsCancellationRequested) RuleResult(RuleError(error),true);
                    }
                    finally { operation=null; manualRules=false; show(); }
                }
            };
            sync.Click+=async delegate { if (sync.IsEnabled) await run(null); };
            import.Click+=async delegate {
                if (!import.IsEnabled) return;
                var picker = new OpenFileDialog { Title="选择签名规则文件",Filter="规则清单 (*.txt)|*.txt",
                    Multiselect=false,CheckFileExists=true,CheckPathExists=true };
                if (picker.ShowDialog(panel)==true && !ended) await run(picker.FileName);
            };
        }
    }
}
