using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.App.Views.Dialogs;

public static class TaskManagerDialogs
{
    public static async Task ShowMessageAsync(Window owner, string title, string message)
    {
        var loc = Localizer.Instance;
        var dlg = CreateDialogShell(title, 440, 200);

        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        okBtn.Click += (_, _) => dlg.Close();

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                CreateButtonRow(okBtn),
                new ScrollViewer
                {
                    Content = new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };

        await dlg.ShowDialog(owner);
    }

    public static async Task<bool> ShowConfirmationAsync(Window owner, string title, string message)
    {
        var loc = Localizer.Instance;
        var dlg = CreateDialogShell(title, 460, 210);
        bool confirmed = false;

        var yesBtn = MakeWin7Button(loc["Dlg_OK"]);
        var cancelBtn = MakeWin7Button(loc["Dlg_Cancel"], isCancel: true);

        yesBtn.Click += (_, _) => { confirmed = true; dlg.Close(); };
        cancelBtn.Click += (_, _) => { confirmed = false; dlg.Close(); };

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                CreateButtonRow(yesBtn, cancelBtn),
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };

        await dlg.ShowDialog(owner);
        return confirmed;
    }

    public static async Task ShowNewTaskDialogAsync(Window owner, IWindowProvider windowProvider)
    {
        var loc = Localizer.Instance;
        var dlg = CreateDialogShell(loc["Dlg_NewTask_Title"], 440, 215);

        var inputBox = new TextBox
        {
            PlaceholderText = OperatingSystem.IsWindows() ? "cmd, notepad, explorer..." : "bash, xterm, top...",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var adminCheck = new CheckBox
        {
            Content = loc["Dlg_NewTask_Admin"],
            Margin = new Thickness(0, 8, 0, 0)
        };

        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        var cancelBtn = MakeWin7Button(loc["Dlg_Cancel"], isCancel: true);
        var browseBtn = MakeWin7Button(loc["Dlg_Browse"]);

        browseBtn.Click += async (_, _) =>
        {
            var files = await dlg.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = loc["Dlg_NewTask_Title"],
                AllowMultiple = false
            });
            if (files.Count > 0)
            {
                var localPath = files[0].TryGetLocalPath();
                if (!string.IsNullOrEmpty(localPath))
                    inputBox.Text = localPath.Contains(' ') ? $"\"{localPath}\"" : localPath;
            }
        };

        okBtn.Click += async (_, _) =>
        {
            var cmd = inputBox.Text?.Trim();
            if (string.IsNullOrEmpty(cmd)) return;
            var res = windowProvider.StartNewTask(cmd, adminCheck.IsChecked == true);
            if (res.Success)
                dlg.Close();
            else
                await ShowMessageAsync(dlg, loc["Dlg_NewTask_Title"], res.Message);
        };
        cancelBtn.Click += (_, _) => dlg.Close();

        var openGrid = new Grid
        {
            ColumnDefinitions = new Avalonia.Controls.ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 10, 0, 0)
        };
        openGrid.Children.Add(new TextBlock
        {
            Text = loc["Dlg_NewTask_OpenLabel"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        Grid.SetColumn(inputBox, 1);
        openGrid.Children.Add(inputBox);

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                CreateButtonRow(okBtn, cancelBtn, browseBtn),
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = loc["Dlg_NewTask_Prompt"], TextWrapping = TextWrapping.Wrap },
                        openGrid,
                        adminCheck
                    }
                }
            }
        };

        dlg.Opened += (_, _) => inputBox.Focus();
        await dlg.ShowDialog(owner);
    }

    public static async Task<bool> ShowSelectColumnsDialogAsync<TId, TRow>(
        Window owner,
        IReadOnlyList<ColumnDescriptor<TId, TRow>> descriptors,
        List<TId> visibleColumns)
        where TId : struct, Enum
    {
        var loc = Localizer.Instance;
        int height = descriptors.Count > 20 ? 520 : 300;
        var dlg = CreateDialogShell(loc["Dlg_SelectColumns_Title"], 560, height);
        bool saved = false;

        var checkboxes = new List<(ColumnDescriptor<TId, TRow> Desc, CheckBox Box)>(descriptors.Count);
        var twoColGrid = new UniformGrid { Columns = descriptors.Count > 8 ? 2 : 1 };

        foreach (var d in descriptors)
        {
            var cb = new CheckBox
            {
                Content = loc[d.TitleKey],
                IsChecked = d.IsPinned || visibleColumns.Contains(d.Id),
                IsEnabled = !d.IsPinned,
                Margin = new Thickness(4, 2)
            };
            checkboxes.Add((d, cb));
            twoColGrid.Children.Add(cb);
        }

        var selectAllBtn = MakeWin7Button(loc.Language == AppLanguage.Russian ? "Выбрать все" : "Select All");
        var resetBtn = MakeWin7Button(loc.Language == AppLanguage.Russian ? "По умолчанию" : "Defaults");
        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        var cancelBtn = MakeWin7Button(loc["Dlg_Cancel"], isCancel: true);

        selectAllBtn.Click += (_, _) =>
        {
            foreach (var (_, cb) in checkboxes) cb.IsChecked = true;
        };
        resetBtn.Click += (_, _) =>
        {
            foreach (var (d, cb) in checkboxes) cb.IsChecked = d.IsPinned || d.DefaultVisible;
        };
        okBtn.Click += (_, _) =>
        {
            // Preserve existing order for columns that stayed visible; append newly checked ones
            var selectedIds = checkboxes.Where(x => x.Box.IsChecked == true).Select(x => x.Desc.Id).ToHashSet();
            var updated = visibleColumns.Where(id => selectedIds.Contains(id)).ToList();
            foreach (var (d, _) in checkboxes)
            {
                if (selectedIds.Contains(d.Id) && !updated.Contains(d.Id))
                    updated.Add(d.Id);
            }
            visibleColumns.Clear();
            visibleColumns.AddRange(updated);
            saved = true;
            dlg.Close();
        };
        cancelBtn.Click += (_, _) => dlg.Close();

        var prompt = new TextBlock
        {
            Text = loc["Dlg_SelectColumns_Prompt"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        DockPanel.SetDock(prompt, Dock.Top);

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                prompt,
                CreateButtonRow(selectAllBtn, resetBtn, okBtn, cancelBtn),
                new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(130, 135, 144)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6),
                    Child = new ScrollViewer { Content = twoColGrid }
                }
            }
        };

        await dlg.ShowDialog(owner);
        return saved;
    }

    public static async Task ShowSetAffinityDialogAsync(
        Window owner,
        ProcessSnapshot proc,
        IProcessProvider procProvider)
    {
        var loc = Localizer.Instance;
        var affinity = procProvider.GetAffinity(proc.Pid);
        if (affinity is null)
        {
            await ShowMessageAsync(owner, loc["Dlg_Affinity_Title"], loc["Val_NotAllowed"]);
            return;
        }

        var dlg = CreateDialogShell($"{loc["Dlg_Affinity_Title"]} — {proc.DisplayImageName}", 390, 420);

        var groupCombo = new ComboBox { SelectedIndex = affinity.CurrentGroup, IsVisible = affinity.ProcessorGroupCount > 1 };
        for (int g = 0; g < affinity.ProcessorGroupCount; g++)
            groupCombo.Items.Add($"{loc["Dlg_Affinity_Group"]} {g}");

        var allCheck = new CheckBox { Content = loc["Dlg_Affinity_All"], Margin = new Thickness(4, 2, 4, 6), FontWeight = FontWeight.SemiBold };
        var coreChecks = new List<CheckBox>(affinity.LogicalProcessorsInGroup);
        var listPanel = new StackPanel { Spacing = 2 };
        listPanel.Children.Add(allCheck);

        bool suppressSync = false;
        for (int c = 0; c < affinity.LogicalProcessorsInGroup; c++)
        {
            bool bitSet = (affinity.AffinityMask & (1UL << c)) != 0;
            var cb = new CheckBox { Content = $"ЦП {c}", IsChecked = bitSet, Margin = new Thickness(14, 1, 4, 1) };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (suppressSync) return;
                suppressSync = true;
                allCheck.IsChecked = coreChecks.All(x => x.IsChecked == true);
                suppressSync = false;
            };
            coreChecks.Add(cb);
            listPanel.Children.Add(cb);
        }

        allCheck.IsChecked = coreChecks.All(x => x.IsChecked == true);
        allCheck.IsCheckedChanged += (_, _) =>
        {
            if (suppressSync) return;
            suppressSync = true;
            bool target = allCheck.IsChecked == true;
            foreach (var cb in coreChecks) cb.IsChecked = target;
            suppressSync = false;
        };

        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        var cancelBtn = MakeWin7Button(loc["Dlg_Cancel"], isCancel: true);

        okBtn.Click += async (_, _) =>
        {
            ulong mask = 0;
            for (int i = 0; i < coreChecks.Count; i++)
                if (coreChecks[i].IsChecked == true)
                    mask |= (1UL << i);

            if (mask == 0)
            {
                await ShowMessageAsync(dlg, loc["Dlg_Affinity_Title"], "Выберите хотя бы один процессор.");
                return;
            }

            int grp = Math.Max(0, groupCombo.SelectedIndex);
            var res = procProvider.SetAffinity(proc.Pid, grp, mask);
            if (res.Success) dlg.Close();
            else await ShowMessageAsync(dlg, loc["Dlg_Affinity_Title"], res.Message);
        };
        cancelBtn.Click += (_, _) => dlg.Close();

        var topStack = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new TextBlock { Text = loc["Dlg_Affinity_Prompt"], TextWrapping = TextWrapping.Wrap },
                groupCombo
            }
        };
        DockPanel.SetDock(topStack, Dock.Top);

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                topStack,
                CreateButtonRow(okBtn, cancelBtn),
                new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(130, 135, 144)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6),
                    Child = new ScrollViewer { Content = listPanel }
                }
            }
        };

        await dlg.ShowDialog(owner);
    }

    public static async Task ShowProcessPropertiesDialogAsync(Window owner, ProcessSnapshot proc)
    {
        var loc = Localizer.Instance;
        var dlg = CreateDialogShell($"{loc["Proc_Ctx_Properties"]} — {proc.DisplayImageName} (PID {proc.Pid})", 540, 480);

        var grid = new Grid { ColumnDefinitions = new Avalonia.Controls.ColumnDefinitions("195,*"), Margin = new Thickness(4) };
        int rowIdx = 0;

        foreach (var col in CoreColumns.ProcessColumns)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = new TextBlock
            {
                Text = loc[col.TitleKey] + ":",
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(2, 3, 8, 3)
            };
            var v = new SelectableTextBlock
            {
                Text = col.FormatValue(proc, loc),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 3)
            };
            Grid.SetRow(k, rowIdx); Grid.SetColumn(k, 0);
            Grid.SetRow(v, rowIdx); Grid.SetColumn(v, 1);
            grid.Children.Add(k);
            grid.Children.Add(v);
            rowIdx++;
        }

        if (!string.IsNullOrEmpty(proc.HostedServicesSummary))
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = new TextBlock { Text = loc["Tab_Services"] + ":", FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 3, 8, 3) };
            var v = new SelectableTextBlock { Text = proc.HostedServicesSummary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 3) };
            Grid.SetRow(k, rowIdx); Grid.SetColumn(k, 0);
            Grid.SetRow(v, rowIdx); Grid.SetColumn(v, 1);
            grid.Children.Add(k);
            grid.Children.Add(v);
        }

        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        okBtn.Click += (_, _) => dlg.Close();

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                CreateButtonRow(okBtn),
                new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(130, 135, 144)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8),
                    Child = new ScrollViewer { Content = grid }
                }
            }
        };

        await dlg.ShowDialog(owner);
    }

    public static async Task ShowSendMessageDialogAsync(
        Window owner,
        UserSessionInfo session,
        IUserSessionProvider sessionProvider)
    {
        var loc = Localizer.Instance;
        var dlg = CreateDialogShell($"{loc["User_Btn_SendMessage"]} ({session.UserName})", 420, 260);

        var titleBox = new TextBox { Text = loc["AppTitleCrossPlatform"] };
        var bodyBox = new TextBox { AcceptsReturn = true, Height = 95, TextWrapping = TextWrapping.Wrap };

        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        var cancelBtn = MakeWin7Button(loc["Dlg_Cancel"], isCancel: true);

        okBtn.Click += async (_, _) =>
        {
            var res = sessionProvider.SendMessage(session.SessionId, titleBox.Text ?? "", bodyBox.Text ?? "");
            if (res.Success) dlg.Close();
            else await ShowMessageAsync(dlg, loc["User_Btn_SendMessage"], res.Message);
        };
        cancelBtn.Click += (_, _) => dlg.Close();

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                CreateButtonRow(okBtn, cancelBtn),
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = loc.Language == AppLanguage.Russian ? "Заголовок:" : "Title:" },
                        titleBox,
                        new TextBlock { Text = loc.Language == AppLanguage.Russian ? "Сообщение:" : "Message:" },
                        bodyBox
                    }
                }
            }
        };

        await dlg.ShowDialog(owner);
    }

    public static async Task ShowHelpOrAboutAsync(Window owner, bool isAbout, string platformName)
    {
        var loc = Localizer.Instance;
        bool ru = loc.Language == AppLanguage.Russian;
        string title = isAbout ? loc["Menu_Help_About"] : loc["Menu_Help_Topics"];
        string text = isAbout
            ? (ru
                ? $"Кроссплатформенный Диспетчер задач (архитектура Windows 7)\nСтек: C# / .NET 11 (net11.0) + Avalonia UI 12.2\nПлатформа: {platformName}\n\nРеализованы все 6 вкладок, 31 столбец процессов, 26 столбцов сети, 11 показателей быстродействия, 5-сегментный Монитор ресурсов, живая гистограмма ЦП в трее и режим Tiny Footprint."
                : $"Cross-Platform Task Manager (Windows 7 Architecture)\nStack: C# / .NET 11 (net11.0) + Avalonia UI 12.2\nPlatform: {platformName}\n\nIncludes all 6 classic tabs, 31 Process columns, 26 Networking columns, 11 Performance metrics, 5-segment Resource Monitor, live Tray CPU histogram, and Tiny Footprint Mode.")
            : (ru
                ? "Горячие клавиши и приёмы Диспетчера задач Windows 7:\n" +
                  "• F5 — Внеочередное обновление всех показателей\n" +
                  "• Удержание Ctrl (вкладка «Процессы») — Временно замораживает прыгающие строки при сортировке\n" +
                  "• Ctrl + «Файл → Новая задача» — Аварийный запуск системного терминала (cmd / shell)\n" +
                  "• Двойной щелчок по пустой рамке / графикам — Компактный режим Tiny Footprint (стрелки Влево/Вправо меняют вкладки)\n" +
                  "• Ctrl + Alt + Shift при запуске (или --reset) — Сброс всех настроек к заводским\n\n" +
                  "Модель физической памяти Windows 7:\n" +
                  "• Кэшировано = Ожидание (Standby) + Изменена (Modified)\n" +
                  "• Доступно = Ожидание (Standby) + Свободно (Free)"
                : "Windows 7 Task Manager Shortcuts & Power-User Mechanics:\n" +
                  "• F5 — Refresh all metrics immediately\n" +
                  "• Hold Ctrl (Processes tab) — Temporarily freezes list sorting while polling continues\n" +
                  "• Ctrl + File → New Task — Secret debug hatch launching native terminal directly\n" +
                  "• Double-click empty frame / chart border — Toggle Tiny Footprint Mode (Left/Right switches tabs)\n" +
                  "• Ctrl + Alt + Shift on startup (or --reset) — Reset configuration to factory defaults\n\n" +
                  "Windows 7 Physical Memory Formulas:\n" +
                  "• Cached = Standby + Modified\n" +
                  "• Available = Standby + Free");

        var dlg = CreateDialogShell(title, 520, isAbout ? 250 : 340);
        var okBtn = MakeWin7Button(loc["Dlg_OK"], isDefault: true);
        okBtn.Click += (_, _) => dlg.Close();

        dlg.Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                CreateButtonRow(okBtn),
                new ScrollViewer
                {
                    Content = new SelectableTextBlock
                    {
                        Text = text,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 19
                    }
                }
            }
        };

        await dlg.ShowDialog(owner);
    }

    private static Window CreateDialogShell(string title, double width, double height)
        => new()
        {
            Title = title,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.FromRgb(240, 240, 240))
        };

    private static Button MakeWin7Button(string text, bool isDefault = false, bool isCancel = false)
    {
        var btn = new Button
        {
            Content = text,
            IsDefault = isDefault,
            IsCancel = isCancel,
            MinWidth = 84
        };
        btn.Classes.Add("win7btn");
        return btn;
    }

    private static StackPanel CreateButtonRow(params Button[] buttons)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(panel, Dock.Bottom);
        foreach (var b in buttons)
            panel.Children.Add(b);
        return panel;
    }
}
