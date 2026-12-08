using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;
using GeekDesk.ViewModel;

namespace GeekDesk.App;

public partial class ReminderManagerWindow : Window
{
    private MainViewModel _vm;
    private bool _showHistory;

    public ReminderManagerWindow()
    {
        InitializeComponent();
    }

    public ReminderManagerWindow(MainViewModel vm) : this()
    {
        _vm = vm;
        Refresh();
    }

    private void Refresh()
    {
        var list = _showHistory ? _vm.Data.HiToDoList : _vm.Data.ToDoList;
        ReminderList.ItemsSource = null;
        ReminderList.ItemsSource = list;
        PageTitle.Text = _showHistory ? "历史待办" : "待办列表";
        PageCount.Text = "共 " + list.Count + " 项";
        TodoNav.Background = _showHistory ? Avalonia.Media.Brushes.Transparent : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#EAF2FF"));
        HistoryNav.Background = _showHistory ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#EAF2FF")) : Avalonia.Media.Brushes.Transparent;
        DoneMenuItem.IsVisible = !_showHistory;
        EditMenuItem.IsVisible = !_showHistory;
        DeleteMenuItem.IsVisible = true;
    }

    private void TodoNav_Click(object sender, RoutedEventArgs e)
    {
        _showHistory = false;
        Refresh();
    }

    private void HistoryNav_Click(object sender, RoutedEventArgs e)
    {
        _showHistory = true;
        Refresh();
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_showHistory) { _showHistory = false; Refresh(); }
        var dlg = new ReminderWindow();
        var info = await DialogHelper.Show<ToDoInfo>(dlg, this);
        if (info != null)
        {
            _vm.Data.ToDoList.Add(info);
            _vm.Save();
            Refresh();
        }
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_showHistory) return;
        if (ReminderList.SelectedItem is not ToDoInfo info) return;
        var dlg = new ReminderWindow(info);
        var updated = await DialogHelper.Show<ToDoInfo>(dlg, this);
        if (updated != null)
        {
            int idx = _vm.Data.ToDoList.IndexOf(info);
            if (idx >= 0) _vm.Data.ToDoList[idx] = updated;
            _vm.Save();
            Refresh();
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ReminderList.SelectedItem is not ToDoInfo info) return;
        var list = _showHistory ? _vm.Data.HiToDoList : _vm.Data.ToDoList;
        list.Remove(info);
        _vm.Save();
        Refresh();
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (ReminderList.SelectedItem is not ToDoInfo info || _showHistory) return;
        info.DoneTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        _vm.Data.ToDoList.Remove(info);
        _vm.Data.HiToDoList.Add(info);
        _vm.Save();
        Refresh();
    }

    private void Row_DoubleTapped(object sender, RoutedEventArgs e)
    {
        if (_showHistory) return;
        Edit_Click(sender, e);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
