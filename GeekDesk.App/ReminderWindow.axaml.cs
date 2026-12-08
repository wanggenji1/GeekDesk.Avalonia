using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GeekDesk.App.Services;
using GeekDesk.Constant;
using GeekDesk.ViewModel;
using Quartz;

namespace GeekDesk.App;

public partial class ReminderWindow : Window
{
    public ReminderWindow()
    {
        InitializeComponent();
        TimeBox.Text = DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm:ss");
        CronBox.Text = "0 0 12 * * ?";
        SetTimeRadio.IsCheckedChanged += (_, _) => { if (SetTimeRadio.IsChecked == true) SwitchMode(true); };
        CronRadio.IsCheckedChanged += (_, _) => { if (CronRadio.IsChecked == true) SwitchMode(false); };
        CronBox.TextChanged += (_, _) => RefreshCronPreview();
    }

    /// <summary>编辑已有提醒：预填原值。</summary>
    public ReminderWindow(ToDoInfo info) : this()
    {
        TitleBox.Text = info.Title;
        MsgBox.Text = info.Msg;
        TimeBox.Text = info.ExeTime;
        CronBox.Text = info.Cron;
        bool isCron = info.ExecType == TodoTaskExecType.CRON;
        CronRadio.IsChecked = isCron;
        SetTimeRadio.IsChecked = !isCron;
        SwitchMode(!isCron);
        if (isCron) RefreshCronPreview();
    }

    private void SwitchMode(bool setTime)
    {
        SetTimePanel.IsVisible = setTime;
        CronPanel.IsVisible = !setTime;
        CronPreview.IsVisible = !setTime;
        HintText.IsVisible = setTime;
        HintText.Text = setTime
            ? "到点后弹出提醒，提醒完成后移入历史待办。"
            : "CRON 为 6 位 Quartz 格式：秒 分 时 日 月 周。例：0 0 12 * * ? 表示每天 12 点。";
    }

    /// <summary>CRON 模式下列出接下来十次执行时间。</summary>
    private void RefreshCronPreview()
    {
        CronTimes.ItemsSource = null;
        string cron = CronBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(cron) || !CronExpression.IsValidExpression(cron)) return;
        try
        {
            var exp = new CronExpression(cron);
            var times = new System.Collections.Generic.List<string>();
            var cursor = DateTime.Now;
            for (int i = 0; i < 10; i++)
            {
                var next = exp.GetNextValidTimeAfter(cursor);
                if (!next.HasValue) break;
                times.Add(next.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
                cursor = next.Value.UtcDateTime;
            }
            CronTimes.ItemsSource = times;
        }
        catch { }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string title = TitleBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(title)) { title = "定时提醒"; }

        string exeTime;
        TodoTaskExecType type;
        string cron = null;

        if (CronRadio.IsChecked == true)
        {
            cron = CronBox.Text?.Trim();
            if (!CronExpression.IsValidExpression(cron))
            {
                HintText.Text = "CRON 表达式无效，请检查格式（6 位：秒 分 时 日 月 周）";
                return;
            }
            type = TodoTaskExecType.CRON;
            try
            {
                var exp = new CronExpression(cron);
                var next = exp.GetNextValidTimeAfter(DateTime.Now);
                exeTime = next.HasValue
                    ? next.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")
                    : DateTime.Now.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch { exeTime = DateTime.Now.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss"); }
        }
        else
        {
            exeTime = TimeBox.Text?.Trim();
            if (!ReminderService.ParseTime(exeTime, out _))
            {
                HintText.Text = "时间格式无效，应为 yyyy-MM-dd HH:mm:ss";
                return;
            }
            type = TodoTaskExecType.SET_TIME;
        }

        var info = new ToDoInfo
        {
            Title = title,
            Msg = MsgBox.Text?.Trim(),
            ExeTime = exeTime,
            ExecType = type,
            Cron = cron
        };
        Close(info);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);
}
