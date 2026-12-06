using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace ValheimModUpdater;

internal sealed class MainForm : Form
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ModUpdateChecker _checker = new();
    private readonly ModRepositoryClient _repositories = new();
    private AppSettings _settings = new();
    private readonly TextBox _gamePath = new() { Dock = DockStyle.Fill };
    private readonly DataGridView _grid = new();
    private readonly ProgressBar _progress = new() { Width = 180, Height = 20, Visible = false };
    private readonly Button _checkAllButton = new() { Text = "Check all", AutoSize = true, Enabled = false };
    private readonly Button _checkNoneButton = new() { Text = "Check none", AutoSize = true, Enabled = false };
    private readonly Button _checkButton = new() { Text = "Check for updates", AutoSize = true };
    private readonly Button _installButton = new() { Text = "Install selected", AutoSize = true, Enabled = false };
    private readonly Button _updateButton = new() { Text = "Update selected", AutoSize = true, Enabled = false };
    private readonly Button _addModButton = new() { Text = "Add mod URL…", AutoSize = true };
    private readonly Button _removeModButton = new() { Text = "Remove selected", AutoSize = true, Enabled = false };
    private readonly Label _status = new() { AutoSize = true, Text = "Choose your Valheim folder, then check for updates. Use the checkboxes to choose mods." };
    private readonly System.Windows.Forms.Timer _progressTimer = new() { Interval = 250 };
    private string? _batchProgressPath;
    private CancellationTokenSource? _operation;

    public MainForm()
    {
        Text = "Valheim Mod Updater";
        MinimumSize = new Size(900, 480);
        Size = new Size(1150, 620);
        StartPosition = FormStartPosition.CenterScreen;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 5, AutoSize = true };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(new Label { Text = "Valheim folder", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 8, 4) }, 0, 0);
        top.Controls.Add(_gamePath, 1, 0);
        var browseButton = new Button { Text = "Browse…", AutoSize = true };
        browseButton.Click += BrowseClicked;
        top.Controls.Add(browseButton, 2, 0);
        top.Controls.Add(_checkButton, 3, 0);
        top.Controls.Add(_addModButton, 4, 0);
        root.Controls.Add(top, 0, 0);

        ConfigureGrid();
        root.Controls.Add(_grid, 0, 1);

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true
        };
        bottom.Controls.Add(_checkAllButton);
        bottom.Controls.Add(_checkNoneButton);
        bottom.Controls.Add(_installButton);
        bottom.Controls.Add(_updateButton);
        bottom.Controls.Add(_removeModButton);
        bottom.Controls.Add(_progress);
        bottom.Controls.Add(_status);
        root.Controls.Add(bottom, 0, 2);

        _checkButton.Click += async (_, _) => await CheckClickedAsync();
        _checkAllButton.Click += (_, _) => SetAllChecked(true);
        _checkNoneButton.Click += (_, _) => SetAllChecked(false);
        _installButton.Click += async (_, _) => await RunBatchAsync(ModBatchAction.Install);
        _updateButton.Click += async (_, _) => await RunBatchAsync(ModBatchAction.Update);
        _addModButton.Click += async (_, _) => await AddModClickedAsync();
        _removeModButton.Click += async (_, _) => await RunBatchAsync(ModBatchAction.Remove);
        _grid.CellValueChanged += (_, _) => UpdateButtonState();
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _progressTimer.Tick += (_, _) => RefreshBatchProgress();
        _settings = SettingsStore.Load();
        _settings.Mods ??= [];
        _gamePath.Text = _settings.GameDirectory;
        Shown += async (_, _) => await CheckClickedAsync();
    }

    private void ConfigureGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.AutoGenerateColumns = false;
        _grid.MultiSelect = false;
        _grid.ReadOnly = false;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            HeaderText = "Select",
            Width = 55,
            DataPropertyName = nameof(GridRow.IsChecked),
            ReadOnly = false
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Mod", Width = 230, DataPropertyName = nameof(GridRow.Definition), ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Installed", Width = 130, DataPropertyName = nameof(GridRow.InstalledVersion), ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Source", Width = 100, DataPropertyName = nameof(GridRow.Source), ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Latest", Width = 130, DataPropertyName = nameof(GridRow.LatestVersion), ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, DataPropertyName = nameof(GridRow.Status), ReadOnly = true });
        _grid.DataSource = new BindingList<GridRow>();
    }

    private async Task CheckClickedAsync()
    {
        if (_operation is not null)
            return;

        try
        {
            var path = Path.GetFullPath(_gamePath.Text.Trim());
            ModUpdateChecker.ValidateGameDirectory(path);
            _settings.GameDirectory = path;
            SettingsStore.Save(_settings);
            var mods = ModCatalog.GetAll(_settings.Mods);
            BeginOperation("Checking installed versions and repository releases…");
            var rows = await _checker.CheckAsync(path, mods, _operation!.Token, (completed, total, mod, finished) =>
            {
                var message = finished
                    ? $"Checked {completed} of {total} packages: {mod.DisplayName}"
                    : $"Checking release {completed + 1} of {total}: {mod.DisplayName}";
                if (finished)
                    SetProgress(completed, total, message);
                else
                    SetWorkingStatus(message);
            });
            var gridRows = (BindingList<GridRow>)_grid.DataSource!;
            gridRows.Clear();
            foreach (var row in rows)
                gridRows.Add(new GridRow(row));

            _status.Text = $"Checked {rows.Count} managed packages across Hexium and Thunderstore. Use the checkboxes to choose mods.";
            UpdateButtonState();
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Operation cancelled.";
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task RunBatchAsync(ModBatchAction action)
    {
        var checkedRows = GetCheckedRows();
        IEnumerable<ModRow> items = action switch
        {
            ModBatchAction.Install => checkedRows.Where(row => row.InstalledVersion == "Unknown" && row.CanApply),
            ModBatchAction.Update => checkedRows.Where(row => row.UpdateAvailable && row.CanApply),
            ModBatchAction.Remove => checkedRows,
            _ => Enumerable.Empty<ModRow>()
        };
        var selected = items.ToList();
        if (selected.Count == 0 || _operation is not null)
            return;

        var names = string.Join(Environment.NewLine, selected.Select(row => $"• {row.Definition.DisplayName}"));
        var explanation = action == ModBatchAction.Remove
            ? "Tracked files will be backed up and uninstalled. Modified or untracked files will be left untouched."
            : "Valheim must be closed. Existing plugin files will be backed up; configs are left alone. Windows will ask for administrator approval before any downloads start.";
        if (MessageBox.Show(this, $"{action} {selected.Count} selected mod(s)?\n\n{names}\n\n{explanation}",
                $"Confirm bulk {action.ToString().ToLowerInvariant()}", MessageBoxButtons.YesNo,
                action == ModBatchAction.Remove ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var requestPath = Path.Combine(AppPaths.StagingDirectory, $"{Guid.NewGuid():N}.batch.json");
        var resultPath = Path.ChangeExtension(requestPath, ".result.json");
        ModBatchResult? batchResult = null;
        try
        {
            BeginOperation(action == ModBatchAction.Remove
                ? $"Waiting for administrator approval to remove {selected.Count} selected mods…"
                : $"Waiting for administrator approval to install or update {selected.Count} selected mods…");
            Directory.CreateDirectory(AppPaths.StagingDirectory);
            var request = new ModBatchRequest
            {
                GameDirectory = Path.GetFullPath(_gamePath.Text.Trim()),
                ProgressPath = Path.ChangeExtension(requestPath, ".progress.json"),
                Items = selected.Select(row => new ModBatchItem { Key = row.Definition.Key, Action = action }).ToList()
            };
            await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request, JsonOptions));

            var startInfo = new ProcessStartInfo(Application.ExecutablePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppContext.BaseDirectory
            };
            startInfo.ArgumentList.Add("--batch-job");
            startInfo.ArgumentList.Add(requestPath);

            _batchProgressPath = request.ProgressPath;
            _progressTimer.Start();
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Windows did not start the elevated batch worker.");
            await process.WaitForExitAsync();
            if (!File.Exists(resultPath))
                throw new IOException("The elevated batch worker did not return a result. Check the staging folder and try again.");
            batchResult = JsonSerializer.Deserialize<ModBatchResult>(await File.ReadAllTextAsync(resultPath), JsonOptions)
                ?? throw new InvalidDataException("The elevated batch worker returned an invalid result.");
        }
        catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            _status.Text = "Administrator approval was cancelled; no downloads or mod file changes were made.";
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
        }
        finally
        {
            _progressTimer.Stop();
            _batchProgressPath = null;
            foreach (var path in new[] { requestPath, resultPath, Path.ChangeExtension(requestPath, ".progress.json"), Path.ChangeExtension(requestPath, ".progress.json.tmp") })
            {
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch { }
            }
            EndOperation();
        }

        if (batchResult is null)
            return;

        var succeeded = batchResult.Items.Count(item => item.Success);
        var failed = batchResult.Items.Count - succeeded;
        var details = string.Join(Environment.NewLine, batchResult.Items.Select(item =>
            $"{(item.Success ? "✓" : "✗")} {item.Key}: {item.Message}"));
        if (failed > 0)
            MessageBox.Show(this, details, "Bulk operation results", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else
            _status.Text = $"Bulk {action.ToString().ToLowerInvariant()} complete: {succeeded} succeeded.";

        try
        {
            _settings = SettingsStore.Load();
            await CheckClickedAsync();
            _status.Text = $"Bulk {action.ToString().ToLowerInvariant()} complete: {succeeded} succeeded, {failed} failed.";
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
        }
    }

    private List<ModRow> GetCheckedRows() => ((BindingList<GridRow>)_grid.DataSource!)
        .Where(row => row.IsChecked)
        .Select(row => row.Row)
        .ToList();

    private void SetAllChecked(bool isChecked)
    {
        foreach (var row in (BindingList<GridRow>)_grid.DataSource!)
            row.IsChecked = isChecked;
        UpdateButtonState();
    }

    private void UpdateButtonState()
    {
        var checkedRows = GetCheckedRows();
        _checkAllButton.Enabled = _operation is null && checkedRows.Count < ((BindingList<GridRow>)_grid.DataSource!).Count;
        _checkNoneButton.Enabled = _operation is null && checkedRows.Count > 0;
        _installButton.Enabled = _operation is null && checkedRows.Any(row => row.InstalledVersion == "Unknown" && row.CanApply);
        _updateButton.Enabled = _operation is null && checkedRows.Any(row => row.UpdateAvailable && row.CanApply);
        _removeModButton.Enabled = _operation is null && checkedRows.Count > 0;
    }

    private void BeginOperation(string message)
    {
        _operation = new CancellationTokenSource();
        _checkButton.Enabled = false;
        _checkAllButton.Enabled = false;
        _checkNoneButton.Enabled = false;
        _installButton.Enabled = false;
        _updateButton.Enabled = false;
        _addModButton.Enabled = false;
        _removeModButton.Enabled = false;
        _status.Text = message;
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.MarqueeAnimationSpeed = 25;
        _progress.Visible = true;
        UseWaitCursor = true;
    }

    private void SetProgress(int completed, int total, string message)
    {
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.MarqueeAnimationSpeed = 0;
        _progress.Maximum = Math.Max(1, total);
        _progress.Value = Math.Clamp(completed, 0, _progress.Maximum);
        _status.Text = message;
    }

    private void SetWorkingStatus(string message)
    {
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.MarqueeAnimationSpeed = 25;
        _status.Text = message;
    }

    private void RefreshBatchProgress()
    {
        if (_batchProgressPath is null || !File.Exists(_batchProgressPath))
            return;

        try
        {
            var progress = JsonSerializer.Deserialize<ModBatchProgress>(File.ReadAllText(_batchProgressPath), JsonOptions);
            if (progress is not null)
            {
                var message = $"{progress.Message} ({progress.Completed} of {progress.Total} mods complete)";
                if (progress.IsWorking)
                {
                    SetWorkingStatus(message);
                }
                else
                {
                    SetProgress(progress.Completed, progress.Total, message);
                }
            }
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    private void EndOperation()
    {
        _progressTimer.Stop();
        _batchProgressPath = null;
        _operation?.Dispose();
        _operation = null;
        _checkButton.Enabled = true;
        _addModButton.Enabled = true;
        _progress.Visible = false;
        _progress.Style = ProgressBarStyle.Blocks;
        UseWaitCursor = false;
        UpdateButtonState();
    }

    private void BrowseClicked(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select the Valheim folder containing valheim.exe and BepInEx\\plugins.",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_gamePath.Text) ? _gamePath.Text : AppPaths.DefaultGameDirectory
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _gamePath.Text = dialog.SelectedPath;
    }

    private async Task AddModClickedAsync()
    {
        var pageUrl = PromptText("Add mod from repository", "Paste the official Hexium or Thunderstore package page URL:");
        if (string.IsNullOrWhiteSpace(pageUrl))
            return;

        try
        {
            _ = ModRepositoryClient.ParseModPageUrl(pageUrl);
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
            return;
        }

        var added = false;
        try
        {
            BeginOperation("Loading package details…");
            var imported = await _repositories.ResolveModPageAsync(pageUrl, _operation!.Token);
            var definition = imported.Definition;
            if (ModCatalog.GetAll(_settings.Mods).Any(mod => mod.Key.Equals(definition.Key, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("That package is already in the mod list.");

            var summary = $"Add {definition.DisplayName} from {definition.SourceName}?\n\n{definition.Key}";
            if (MessageBox.Show(this, summary, "Confirm mod", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _settings.Mods.Add(definition);
            SettingsStore.Save(_settings);
            added = true;
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Operation cancelled.";
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
        }
        finally
        {
            EndOperation();
        }

        if (added)
            await CheckClickedAsync();
    }

    private string? PromptText(string title, string prompt)
    {
        using var dialog = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(500, 135)
        };
        var label = new Label { Text = prompt, AutoSize = false, Location = new Point(12, 12), Size = new Size(476, 36) };
        var input = new TextBox { Location = new Point(12, 52), Size = new Size(476, 24) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(326, 92), Size = new Size(78, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(410, 92), Size = new Size(78, 28) };
        dialog.Controls.AddRange([label, input, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK ? input.Text.Trim() : null;
    }

    private void ShowError(string message)
    {
        _status.Text = "Action failed.";
        MessageBox.Show(this, message, "Valheim Mod Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private sealed class GridRow(ModRow row) : INotifyPropertyChanged
    {
        private bool _isChecked;

        public event PropertyChangedEventHandler? PropertyChanged;

        public ModRow Row { get; } = row;
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value)
                    return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public string Definition => Row.Definition.DisplayName;
        public string InstalledVersion => Row.InstalledVersion;
        public string Source => Row.Definition.SourceName;
        public string LatestVersion => Row.LatestVersion;
        public string Status => Row.Status;
    }
}
