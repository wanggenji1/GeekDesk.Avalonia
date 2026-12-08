using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GeekDesk.App;

public partial class ReminderNotification : Window
{
    private readonly Action<GeekDesk.ViewModel.ToDoInfo> _onDone;
    private readonly GeekDesk.ViewModel.ToDoInfo _info;

    public ReminderNotification() { }

    public ReminderNotification(GeekDesk.ViewModel.ToDoInfo info, Action<GeekDesk.ViewModel.ToDoInfo> onDone)
    {
        InitializeComponent();
        _info = info;
        _onDone = onDone;
        TitleText.Text = info.Title ?? "定时提醒";
        MsgText.Text = string.IsNullOrWhiteSpace(info.Msg) ? "您有一条定时提醒" : info.Msg;
        TimeText.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        PositionBottomRight();
        OkBtn.Focus();
    }

    /// <summary>定位到屏幕工作区右下角（原版行为）。</summary>
    private void PositionBottomRight()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var area = screen.WorkingArea;
        Position = new PixelPoint(area.X + area.Width - 376, area.Y + area.Height - 306);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _onDone?.Invoke(_info);
        Close();
    }

    private void Delay_Click(object sender, RoutedEventArgs e)
    {
        int amount = int.TryParse(DelayBox.Text, out int n) && n > 0 ? n : 10;
        double minutes = DelayUnit.SelectedIndex switch
        {
            1 => amount * 60.0,       // 时
            2 => amount * 1440.0,     // 天
            _ => (double)amount       // 分
        };
        _info.ExeTime = DateTime.Now.AddMinutes(minutes).ToString("yyyy-MM-dd HH:mm:ss");
        Close();
    }
}
