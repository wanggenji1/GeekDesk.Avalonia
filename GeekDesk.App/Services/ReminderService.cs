using System;
using System.Collections.Generic;
using System.Linq;
using System.Timers;
using GeekDesk.App.ViewModels;
using GeekDesk.Constant;
using GeekDesk.ViewModel;
using Quartz;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 定时提醒：对齐原版 ToDoTask，5 秒轮询 ToDoList，ExeTime 到点弹通知。
    /// CRON 任务弹出后按 CronExpression 计算下一次 ExeTime，不移除；
    /// 指定时间任务弹出后从 ToDoList 移到 HiToDoList。
    /// </summary>
    public sealed class ReminderService : IDisposable
    {
        private readonly MainViewModel _vm;
        private readonly Timer _timer = new Timer(5000);
        private readonly HashSet<ToDoInfo> _active = new HashSet<ToDoInfo>();
        private readonly Action<ToDoInfo> _onDue;

        public ReminderService(MainViewModel vm, Action<ToDoInfo> onDue)
        {
            _vm = vm;
            _onDue = onDue;
            _timer.Elapsed += Check;
        }

        public void Start() => _timer.Start();
        public void Stop() => _timer.Stop();

        private void Check(object sender, ElapsedEventArgs e)
        {
            try
            {
                DateTime now = DateTime.Now;
                var due = _vm.Data.ToDoList
                    .Where(t => t != null && !string.IsNullOrEmpty(t.ExeTime))
                    .Where(t => ParseTime(t.ExeTime, out var dt) && dt <= now && !_active.Contains(t))
                    .ToList();

                foreach (var info in due)
                {
                    _active.Add(info);
                    try { _onDue?.Invoke(info); } catch { }
                    // CRON：重排下一次；指定时间：移到历史
                    if (info.ExecType == TodoTaskExecType.CRON && !string.IsNullOrWhiteSpace(info.Cron))
                    {
                        try
                        {
                            var exp = new CronExpression(info.Cron);
                            var next = exp.GetNextValidTimeAfter(now);
                            if (next.HasValue)
                                info.ExeTime = next.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
                        }
                        catch { }
                    }
                    else
                    {
                        _vm.Data.ToDoList.Remove(info);
                        _vm.Data.HiToDoList.Add(info);
                    }
                    _active.Remove(info);
                }
            }
            catch { }
        }

        internal static bool ParseTime(string s, out DateTime dt)
        {
            return DateTime.TryParse(s, out dt)
                || DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out dt);
        }

        public void Dispose() => _timer.Dispose();
    }
}
