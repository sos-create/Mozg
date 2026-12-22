using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Mozg.Setup;

internal sealed class SetupForm : Form
{
    private sealed record DriveChoice(DriveInfo Drive, string Display);

    private readonly ComboBox _driveBox = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 430,
        Font = new Font("Segoe UI", 10)
    };

    private readonly TextBox _folderBox = new()
    {
        Width = 430,
        Font = new Font("Segoe UI", 10)
    };

    private readonly Button _browseButton = new()
    {
        Text = "Обзор...",
        Width = 100,
        Height = 32
    };

    private readonly Button _installButton = new()
    {
        Text = "Установить Mozg",
        Width = 180,
        Height = 40
    };

    private readonly Button _cancelButton = new()
    {
        Text = "Отмена",
        Width = 110,
        Height = 40,
        Enabled = false
    };

    private readonly Button _openFolderButton = new()
    {
        Text = "Открыть папку",
        Width = 140,
        Height = 40,
        Visible = false
    };

    private readonly ProgressBar _progressBar = new()
    {
        Width = 600,
        Height = 18,
        Style = ProgressBarStyle.Continuous
    };

    private readonly Label _statusLabel = new()
    {
        AutoSize = false,
        Width = 600,
        Height = 32,
        Text = "Выбери накопитель и нажми «Установить Mozg»."
    };

    private readonly Label _spaceLabel = new()
    {
        AutoSize = false,
        Width = 600,
        Height = 38,
        ForeColor = Color.FromArgb(180, 190, 205)
    };

    private readonly List<DriveChoice> _drives = [];
    private CancellationTokenSource? _installCancellation;
    private string? _installedPath;
    private bool _allowClose;
    private bool _closeWhenCancelled;

    public SetupForm()
    {
        Text = "Установка Mozg";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ClientSize = new Size(680, 450);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(24, 28, 36);
        ForeColor = Color.FromArgb(235, 239, 245);

        BuildLayout();
        LoadAvailableDrives();
        FormClosing += HandleFormClosing;
    }

    private void BuildLayout()
    {
        var header = new Label
        {
            Text = "Установка Mozg",
            Font = new Font("Segoe UI Semibold", 21, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(28, 22)
        };
        Controls.Add(header);

        var description = new Label
        {
            Text = "Установщик сам загрузит программу, нейросеть и распознавание речи.",
            AutoSize = true,
            ForeColor = Color.FromArgb(185, 196, 211),
            Location = new Point(31, 64)
        };
        Controls.Add(description);

        var driveLabel = new Label
        {
            Text = "Накопитель для установки",
            AutoSize = true,
            Location = new Point(31, 113),
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold)
        };
        Controls.Add(driveLabel);

        _driveBox.Location = new Point(31, 139);
        _driveBox.SelectedIndexChanged += (_, _) => UpdateDefaultFolder();
        Controls.Add(_driveBox);

        var folderLabel = new Label
        {
            Text = "Папка установки",
            AutoSize = true,
            Location = new Point(31, 190),
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold)
        };
        Controls.Add(folderLabel);

        _folderBox.Location = new Point(31, 216);
        _folderBox.Width = 485;
        Controls.Add(_folderBox);

        _browseButton.Location = new Point(526, 215);
        _browseButton.Click += BrowseButton_Click;
        Controls.Add(_browseButton);

        _spaceLabel.Location = new Point(31, 260);
        Controls.Add(_spaceLabel);

        _progressBar.Location = new Point(31, 317);
        Controls.Add(_progressBar);

        _statusLabel.Location = new Point(31, 342);
        Controls.Add(_statusLabel);

        _installButton.Location = new Point(31, 397);
        _installButton.Click += InstallButton_Click;
        Controls.Add(_installButton);

        _cancelButton.Location = new Point(222, 397);
        _cancelButton.Click += (_, _) => _installCancellation?.Cancel();
        Controls.Add(_cancelButton);

        _openFolderButton.Location = new Point(481, 397);
        _openFolderButton.Click += (_, _) => OpenInstalledFolder();
        Controls.Add(_openFolderButton);

        var footer = new Label
        {
            Text = "Mozg не запускается автоматически. После установки открой Start-Mozg.cmd.",
            AutoSize = true,
            ForeColor = Color.FromArgb(145, 158, 177),
            Location = new Point(31, 376)
        };
        Controls.Add(footer);
    }

    private void LoadAvailableDrives()
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady ||
                    drive.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
                    string.Equals(drive.RootDirectory.FullName, systemRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                var free = FormatBytes(drive.AvailableFreeSpace);
                var total = FormatBytes(drive.TotalSize);
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Без метки" : drive.VolumeLabel;
                var display = $"{drive.Name}  {label}  ·  свободно {free} из {total}";
                _drives.Add(new DriveChoice(drive, display));
                _driveBox.Items.Add(display);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        if (_drives.Count == 0)
        {
            _statusLabel.Text = "Не найден накопитель, отличный от системного. Подключи внешний диск.";
            _installButton.Enabled = false;
            _spaceLabel.Text = "Поддерживаются доступные диски Windows с файловой системой.";
            return;
        }

        var removableIndex = _drives.FindIndex(item => item.Drive.DriveType == DriveType.Removable);
        _driveBox.SelectedIndex = removableIndex >= 0 ? removableIndex : 0;
    }

    private void UpdateDefaultFolder()
    {
        var selected = SelectedDrive;
        if (selected is null) return;
        _folderBox.Text = Path.Combine(selected.Drive.RootDirectory.FullName, "Mozg");
        UpdateSpaceLabel();
    }

    private DriveChoice? SelectedDrive =>
        _driveBox.SelectedIndex >= 0 && _driveBox.SelectedIndex < _drives.Count
            ? _drives[_driveBox.SelectedIndex]
            : null;

    private void UpdateSpaceLabel()
    {
        var selected = SelectedDrive;
        if (selected is null) return;
        try
        {
            var path = _folderBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(path)) path = Path.Combine(selected.Drive.RootDirectory.FullName, "Mozg");
            var required = InstallerEngine.EstimateRequiredSpace(path);
            _spaceLabel.Text = $"Потребуется примерно {FormatBytes(required)} свободного места. Модели, которые уже установлены, повторно не загружаются.";
        }
        catch
        {
            _spaceLabel.Text = "Проверь путь установки.";
        }
    }

    private void BrowseButton_Click(object? sender, EventArgs e)
    {
        var selected = SelectedDrive;
        if (selected is null) return;
        using var dialog = new FolderBrowserDialog
        {
            Description = "Выбери папку, внутри которой будет создана установка Mozg.",
            SelectedPath = selected.Drive.RootDirectory.FullName,
            ShowNewFolderButton = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            var selectedFolder = Path.Combine(dialog.SelectedPath, "Mozg");
            var root = Path.GetPathRoot(selectedFolder);
            var index = _drives.FindIndex(item => string.Equals(
                item.Drive.RootDirectory.FullName, root, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) _driveBox.SelectedIndex = index;
            _folderBox.Text = selectedFolder;
            UpdateSpaceLabel();
        }
    }

    private async void InstallButton_Click(object? sender, EventArgs e)
    {
        var selected = SelectedDrive;
        if (selected is null)
        {
            MessageBox.Show(this, "Подключи и выбери накопитель для установки.", "Mozg",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string installRoot;
        try
        {
            installRoot = ValidateInstallPath(selected);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Неверная папка установки",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (Directory.Exists(installRoot) &&
            Directory.EnumerateFileSystemEntries(installRoot).Any() &&
            !File.Exists(Path.Combine(installRoot, "Mozg.exe")))
        {
            MessageBox.Show(this,
                "Выбранная папка уже содержит другие файлы. Выбери пустую папку или папку существующей установки Mozg.",
                "Папка занята", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var updating = File.Exists(Path.Combine(installRoot, "Mozg.exe"));
        if (updating)
        {
            var answer = MessageBox.Show(this,
                "В этой папке уже установлена Mozg. Обновить программу? Память, настройки и пользовательские адаптеры будут сохранены.",
                "Обновление Mozg", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
        }

        var requiredBytes = InstallerEngine.EstimateRequiredSpace(installRoot);
        if (selected.Drive.AvailableFreeSpace < requiredBytes)
        {
            MessageBox.Show(this,
                $"Недостаточно места на {selected.Drive.Name}.\r\nТребуется примерно {FormatBytes(requiredBytes)}, свободно {FormatBytes(selected.Drive.AvailableFreeSpace)}.",
                "Недостаточно места", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SetBusy(true);
        _progressBar.Value = 0;
        _statusLabel.Text = "Подготовка установки...";
        _installCancellation = new CancellationTokenSource();

        var progress = new Progress<InstallProgress>(UpdateProgress);
        try
        {
            var engine = new InstallerEngine();
            await engine.InstallAsync(installRoot, progress, _installCancellation.Token);
            _installedPath = installRoot;
            _progressBar.Value = 100;
            _statusLabel.Text = $"Установка завершена. Файлы находятся в {installRoot}";
            _installButton.Text = "Установлено";
            _installButton.Enabled = false;
            _openFolderButton.Visible = true;
            MessageBox.Show(this,
                $"Mozg установлена на выбранный накопитель.\r\n\r\nЗапуск вручную: Start-Mozg.cmd\r\nАвтозапуск Windows не включён.",
                "Установка завершена", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = "Установка отменена. Уже проверенные файлы оставлены, незавершённые загрузки удалены.";
            _progressBar.Value = 0;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Не удалось завершить установку.";
            MessageBox.Show(this,
                $"Не удалось установить Mozg.\r\n\r\n{ex.Message}\r\n\r\nПроверь подключение к интернету и свободное место, затем запусти установщик повторно.",
                "Ошибка установки", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _installCancellation.Dispose();
            _installCancellation = null;
            SetBusy(false);
            if (!string.IsNullOrWhiteSpace(_installedPath))
                _installButton.Enabled = false;
            if (_closeWhenCancelled)
            {
                _allowClose = true;
                Close();
            }
        }
    }

    private string ValidateInstallPath(DriveChoice selected)
    {
        var rawPath = _folderBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new InvalidOperationException("Укажи папку установки.");

        var fullPath = Path.GetFullPath(rawPath);
        var selectedRoot = Path.GetFullPath(selected.Drive.RootDirectory.FullName);
        var pathRoot = Path.GetPathRoot(fullPath);
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);

        if (!string.Equals(pathRoot, selectedRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Папка должна находиться на выбранном накопителе.");

        if (string.Equals(pathRoot, systemRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Установка на системный диск запрещена. Выбери другой накопитель.");

        if (string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar), selectedRoot.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя устанавливать Mozg прямо в корень диска. Выбери папку Mozg.");

        return fullPath;
    }

    private void UpdateProgress(InstallProgress update)
    {
        if (IsDisposed) return;

        if (update.TotalBytes is > 0)
        {
            var fraction = Math.Clamp((double)update.BytesRead / update.TotalBytes.Value, 0, 1);
            double[] stageWeights = [0.10, 0.60, 0.25, 0.05];
            var completedWeight = stageWeights.Take(update.StageIndex).Sum();
            var overall = completedWeight + fraction * stageWeights[update.StageIndex];
            _progressBar.Value = Math.Clamp((int)Math.Round(overall * 100), 0, 100);
            _statusLabel.Text = $"{update.Status}  {FormatBytes(update.BytesRead)} / {FormatBytes(update.TotalBytes.Value)}";
        }
        else
        {
            _statusLabel.Text = update.Status;
        }
    }

    private void SetBusy(bool busy)
    {
        _driveBox.Enabled = !busy;
        _folderBox.Enabled = !busy;
        _browseButton.Enabled = !busy;
        _installButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
    }

    private void OpenInstalledFolder()
    {
        if (string.IsNullOrWhiteSpace(_installedPath) || !Directory.Exists(_installedPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", _installedPath) { UseShellExecute = true });
    }

    private void HandleFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowClose || _installCancellation is null) return;
        if (MessageBox.Show(this, "Отменить установку и закрыть программу?", "Установка Mozg",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            _closeWhenCancelled = true;
            _installCancellation.Cancel();
        }
        e.Cancel = true;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return $"{value:0.##} {units[index]}";
    }
}
