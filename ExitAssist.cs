using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace LocalAceSwitch
{
    internal enum ExitResult { Ready, Waiting, Uncertain, TimedOut, Cancelled }

    // This worker never applies a plan. A fresh full inspection and the normal
    // confirmation dialog are still required after the last window disappears.
    internal static class ExitAssist
    {
        internal static ExitResult State(Mode target, ComponentReport report)
        {
            if (report == null || report.GameUncertain || (target == Mode.Daily && report.Unknown))
                return ExitResult.Uncertain;
            if (report.GameActive || (target == Mode.Daily && !report.CanPause)) return ExitResult.Waiting;
            return ExitResult.Ready;
        }

        internal static bool Available(Mode target, Plan plan, ComponentReport report)
        {
            return plan != null && plan.Edits.Count != 0 && Diagnostics.OnlyOccupied(plan) &&
                State(target,report) == ExitResult.Waiting;
        }

        internal static string Remaining(ComponentReport report, Mode target)
        {
            if (report.GameActive && report.TrayClientProcesses == report.GameProcesses)
                return "登录器仍在运行。若弹出确认框，请在登录器内处理。";
            if (report.GameActive)
                return "仍有 " + report.GameProcesses + " 个游戏相关进程。请留意程序的退出确认。";
            if (target == Mode.Daily && report.OtherActive > 0)
                return "等待 " + report.OtherActive + " 个组件自行结束。无需手动退出 ACE 托盘。";
            return "正在复查运行状态…";
        }

        internal static ExitResult Run(Mode target, IEnumerable<ExitTarget> approved, CancellationToken stop,
            Func<ComponentReport> inspect, Func<ExitTarget,bool> request, Action<string> update,
            int timeoutMs = 30000, int intervalMs = 1800)
        {
            var timer = Stopwatch.StartNew();
            bool first = true;
            int refused = 0;
            bool trayRefused = false;
            while (!stop.IsCancellationRequested)
            {
                var current = inspect();
                if (stop.IsCancellationRequested) return ExitResult.Cancelled;
                var state = State(target,current);
                if (state != ExitResult.Waiting) return state;
                if (timer.ElapsedMilliseconds >= timeoutMs) return ExitResult.TimedOut;
                if (first && current.GameActive)
                {
                    // Never close a replacement window or an application that appeared later.
                    var sent = new HashSet<int>();
                    foreach (var item in approved.OrderByDescending(x => x.Game))
                    {
                        if (stop.IsCancellationRequested) return ExitResult.Cancelled;
                        if (timer.ElapsedMilliseconds >= timeoutMs) return ExitResult.TimedOut;
                        if (sent.Add(item.Pid) && !request(item))
                        {
                            if (item.Tray) trayRefused = true;
                            else refused++;
                        }
                    }
                }
                first = false;
                int left = timeoutMs - (int)timer.ElapsedMilliseconds;
                if (left <= 0) return ExitResult.TimedOut;
                update((trayRefused && current.TrayClientProcesses > 0 ? "未确认托盘菜单退出，请从启动器菜单退出。" :
                    (refused == 0 ? "" : "有窗口未接受请求。") + Remaining(current,target)) +
                    "  " + ((left + 999) / 1000) + " 秒");
                if (stop.WaitHandle.WaitOne(Math.Min(intervalMs,left))) return ExitResult.Cancelled;
            }
            return ExitResult.Cancelled;
        }
    }
}
