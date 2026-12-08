using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;

namespace GeekDesk.App;

public partial class SystemItemWindow : Window
{
    private readonly MainViewModel _vm;

    public SystemItemWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        SystemList.SelectedIndex = 0;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (SystemList.SelectedItem is not ListBoxItem item) return;
        string name = item.Content?.ToString();
        string target = item.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(target)) return;

        var icon = new GeekDesk.ViewModel.IconInfo
        {
            Name_NoWrite = name,
            Path_NoWrite = target,
            IconType = GeekDesk.Constant.IconType.OTHER
        };
        // 写入图标字节：shell: / .cpl / 系统 exe 映射到真实文件提取，避免落库后显示空白。
        try
        {
            string iconSource = IconFactory.ResolveSystemIconSource(icon);
            if (!string.IsNullOrWhiteSpace(iconSource))
            {
                byte[] bytes = IconFactory.ExtractIconBytes(iconSource);
                if (bytes != null && bytes.Length > 0) icon.ImageByteArr_NoWrite = bytes;
            }
        }
        catch { }
        if (_vm.CurrentMenu != null)
        {
            if (_vm.CurrentMenu.IconList == null)
                _vm.CurrentMenu.IconList = new System.Collections.ObjectModel.ObservableCollection<GeekDesk.ViewModel.IconInfo>();
            _vm.CurrentMenu.IconList.Add(icon);
            _vm.RebuildIcons();
            _vm.MarkChangedPublic();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
