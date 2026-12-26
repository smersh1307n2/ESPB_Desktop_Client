using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Espb.ControlClient;
using Espb.ControlClient.Protocol;
using Espb.ControlClient.Transport;
using ESPB_Desktop_Client.Properties;

namespace ESPB_Desktop_Client;

public partial class DeviceManagerView : UserControl
{
    private readonly ObservableCollection<ModuleRowViewModel> _modules = new();
    private EspbControlClient? _client;
    private EspbCapabilities? _lastCaps;
    private CancellationTokenSource? _opCts;
    private bool _isBusy;
    private byte[]? _loadedEspbBytes;
    private uint _loadedEspbCrc;
    private string? _loadedEspbPath;

    public DeviceManagerView()
    {
        InitializeComponent();
        ModulesGrid.ItemsSource = _modules;
        LoadDeviceSettings();
        UpdateUiState();
    }

    public void LoadEspbFileFromTranslator(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }
        SetEspbFile(filePath, saveSettings: true);
        Log($"Loaded translated ESPB file: {filePath}");
    }

    public async Task DisconnectAsync()
    {
        CancelActiveOperation();
        var oldClient = _client;
        _client = null;
        _lastCaps = null;
        if (oldClient is not null)
        {
            try
            {
                await oldClient.DisposeAsync();
            }
            catch (Exception ex)
            {
                Log($"Warning during disconnect: {ex.Message}");
            }
        }
        _modules.Clear();
        ConnectionBadgeText.Text = "Disconnected";
        ConnectionBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
        SummaryText.Text = "Disconnected.";
        CapabilitiesTextBox.Text = "Not connected.";
        UpdateUiState();
    }

    private void LoadDeviceSettings()
    {
        try
        {
            HostTextBox.Text = string.IsNullOrWhiteSpace(Settings.Default.DeviceHost)
                ? "127.0.0.1"
                : Settings.Default.DeviceHost;
            PortTextBox.Text = (Settings.Default.DevicePort > 0 && Settings.Default.DevicePort <= 65535)
                ? Settings.Default.DevicePort.ToString()
                : "5683";
            UriPathTextBox.Text = string.IsNullOrWhiteSpace(Settings.Default.DeviceUriPath)
                ? "ctl"
                : Settings.Default.DeviceUriPath;
            TimeoutTextBox.Text = Settings.Default.DeviceTimeoutSec > 0
                ? Settings.Default.DeviceTimeoutSec.ToString()
                : "3";
            if (!string.IsNullOrWhiteSpace(Settings.Default.DeviceEspbFile) &&
                File.Exists(Settings.Default.DeviceEspbFile))
            {
                SetEspbFile(Settings.Default.DeviceEspbFile, saveSettings: false);
            }
        }
        catch (Exception ex)
        {
            Log($"Error loading device settings: {ex.Message}");
        }
    }

    private void SaveDeviceSettings()
    {
        try
        {
            Settings.Default.DeviceHost = HostTextBox.Text.Trim();
            if (int.TryParse(PortTextBox.Text.Trim(), out int port) && port is > 0 and <= 65535)
            {
                Settings.Default.DevicePort = port;
            }
            Settings.Default.DeviceUriPath = UriPathTextBox.Text.Trim().Trim('/');
            if (int.TryParse(TimeoutTextBox.Text.Trim(), out int sec) && sec > 0)
            {
                Settings.Default.DeviceTimeoutSec = sec;
            }
            Settings.Default.DeviceEspbFile = _loadedEspbPath ?? "";
            Settings.Default.Save();
        }
        catch (Exception ex)
        {
            Log($"Error saving device settings: {ex.Message}");
        }
    }

    private void UpdateUiState()
    {
        bool connected = _client is not null;
        bool ready = connected && !_isBusy;

        ConnectBtn.IsEnabled = !_isBusy;
        DisconnectBtn.IsEnabled = connected && !_isBusy;
        RefreshBtn.IsEnabled = ready;
        AbortSessionBtn.IsEnabled = ready;
        RebootBtn.IsEnabled = ready;
        CancelBtn.IsEnabled = _isBusy;

        HostTextBox.IsEnabled = !connected && !_isBusy;
        PortTextBox.IsEnabled = !connected && !_isBusy;
        UriPathTextBox.IsEnabled = !connected && !_isBusy;
        TimeoutTextBox.IsEnabled = !connected && !_isBusy;
        RetriesTextBox.IsEnabled = !connected && !_isBusy;

        StartBtn.IsEnabled = ready;
        StopBtn.IsEnabled = ready;
        StopAllBtn.IsEnabled = ready;
        RunSeqBtn.IsEnabled = ready;
        ToggleEnabledBtn.IsEnabled = ready;
        ToggleAutoStartBtn.IsEnabled = ready;
        ToggleQuarantineBtn.IsEnabled = ready;
        RemoveBtn.IsEnabled = ready;

        UploadBtn.IsEnabled = ready;
        UpsertBtn.IsEnabled = ready;
        RamRunBtn.IsEnabled = ready;
        CallExportBtn.IsEnabled = ready;
        SwitchBtn.IsEnabled = ready;
        ActivateSetBtn.IsEnabled = ready;
    }

    private async Task RunOperationAsync(string title, Func<EspbControlClient, CancellationToken, Task> action)
    {
        var client = _client;
        if (client is null)
        {
            Log("Not connected to a device.");
            return;
        }
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        _opCts = new CancellationTokenSource();
        UpdateUiState();
        try
        {
            await action(client, _opCts.Token);
        }
        catch (OperationCanceledException)
        {
            Log($"{title}: cancelled.");
        }
        catch (EspbCtlException ex)
        {
            LogCtlException(title, ex);
        }
        catch (Exception ex)
        {
            Log($"{title} failed: {ex.Message}");
        }
        finally
        {
            _opCts?.Dispose();
            _opCts = null;
            _isBusy = false;
            UpdateUiState();
        }
    }

    private void CancelActiveOperation()
    {
        try
        {
            _opCts?.Cancel();
        }
        catch
        {
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        string host = HostTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            Log("Please enter device host or IP address.");
            return;
        }
        if (!int.TryParse(PortTextBox.Text.Trim(), out int port) || port is <= 0 or > 65535)
        {
            Log("Port must be between 1 and 65535.");
            return;
        }
        string uriPath = UriPathTextBox.Text.Trim().Trim('/');
        if (!int.TryParse(TimeoutTextBox.Text.Trim(), out int timeoutSec) || timeoutSec <= 0)
        {
            Log("Timeout must be a positive number of seconds.");
            return;
        }
        if (!int.TryParse(RetriesTextBox.Text.Trim(), out int retries) || retries < 1)
        {
            Log("Retries must be >= 1.");
            return;
        }

        await DisconnectAsync();

        _isBusy = true;
        _opCts = new CancellationTokenSource();
        UpdateUiState();
        EspbControlClient? newClient = null;
        try
        {
            var transport = new CoapUdpTransport(host, port, uriPath, TimeSpan.FromSeconds(timeoutSec), retries);
            newClient = new EspbControlClient(transport);
            Log($"Connecting to coap://{host}:{port}/{uriPath} ...");
            var ping = await newClient.PingAsync(_opCts.Token);
            _client = newClient;
            newClient = null;
            SaveDeviceSettings();

            ConnectionBadgeText.Text = $"Connected (v{ping.ProtocolVersion}, {ping.SessionState})";
            ConnectionBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x69, 0xF0, 0xAE));
            Log($"PING OK: proto_ver={ping.ProtocolVersion}, session={ping.SessionState}");

            await RefreshDeviceStateAsync(_client, _opCts.Token);
        }
        catch (OperationCanceledException)
        {
            Log("Connect cancelled.");
        }
        catch (Exception ex)
        {
            Log($"Connect failed: {ex.Message}");
            ConnectionBadgeText.Text = "Connection failed";
            ConnectionBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
        }
        finally
        {
            if (newClient is not null)
            {
                try { await newClient.DisposeAsync(); } catch { }
            }
            _opCts?.Dispose();
            _opCts = null;
            _isBusy = false;
            UpdateUiState();
        }
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        await DisconnectAsync();
        Log("Disconnected.");
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync("Refresh", RefreshDeviceStateAsync);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelActiveOperation();
    }

    private async Task RefreshDeviceStateAsync(EspbControlClient client, CancellationToken ct)
    {
        var ping = await client.PingAsync(ct);
        var caps = await client.GetCapabilitiesAsync(ct);
        var status = await client.GetStatusAsync(ct);
        var list = await client.ListModulesAsync(pageSize: 16, ct: ct);

        _lastCaps = caps;
        ConnectionBadgeText.Text = $"Connected (v{ping.ProtocolVersion}, {status.SessionState})";
        ConnectionBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x69, 0xF0, 0xAE));
        SummaryText.Text =
            $"Active: {status.ActiveCount}/{caps.MaxActiveSlots} | " +
            $"Heap: {DeviceManagerParsers.FormatBytes(status.FreeHeapBytes)} | " +
            $"SRC: {DeviceManagerParsers.FormatBytes(status.SrcSpace.UsedBytes)}/{DeviceManagerParsers.FormatBytes(status.SrcSpace.PoolSize)} | " +
            $"AOT: {DeviceManagerParsers.FormatBytes(status.AotSpace.UsedBytes)}/{DeviceManagerParsers.FormatBytes(status.AotSpace.PoolSize)} | " +
            $"Chunk: {caps.MaxChunkSize} B | Modules: {list.Count}/{caps.MaxManifestEntries}" +
            (status.SessionState != EspbCtlSessionState.Idle
                ? $" | Session: {status.SessionState} ({status.UploadReceivedBytes} B)"
                : "");
        CapabilitiesTextBox.Text = DeviceManagerParsers.FormatCapabilities(caps);

        uint? prevSelected = (ModulesGrid.SelectedItem as ModuleRowViewModel)?.ModuleId;
        _modules.Clear();
        ModuleRowViewModel? toReselect = null;
        foreach (var item in list)
        {
            var row = new ModuleRowViewModel(item);
            _modules.Add(row);
            if (prevSelected.HasValue && item.ModuleId == prevSelected.Value)
            {
                toReselect = row;
            }
        }
        if (toReselect is not null)
        {
            ModulesGrid.SelectedItem = toReselect;
        }
    }

    private void ModulesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModulesGrid.SelectedItem is not ModuleRowViewModel row)
        {
            return;
        }
        var st = row.Status;
        ModuleIdTextBox.Text = $"0x{st.ModuleId:X8}";
        ModuleVersionTextBox.Text = st.ModuleVersion.ToString();
        OrderTextBox.Text = st.Order.ToString();
        MaxBootAttemptsTextBox.Text = st.MaxBootAttempts.ToString();
        RoleComboBox.SelectedIndex = st.Role == EspbModuleRole.Oneshot ? 1 : 0;
        ExecPolicyComboBox.SelectedIndex = Math.Clamp((int)st.ExecPolicy, 0, ExecPolicyComboBox.Items.Count - 1);
        SourceModeComboBox.SelectedIndex = st.SourceMode == EspbSourceMode.RamCopy ? 1 : 0;
        EntryEnabledCheck.IsChecked = st.Flags.HasFlag(EspbEntryFlags.Enabled);
        EntryAutoStartCheck.IsChecked = st.Flags.HasFlag(EspbEntryFlags.AutoStart);
        EntryQuarantineCheck.IsChecked = st.Flags.HasFlag(EspbEntryFlags.Quarantine);
        var deps = st.DependsOn.Where(id => id != 0).Select(id => $"0x{id:X}");
        DependsOnTextBox.Text = string.Join(", ", deps);

        CallModuleIdTextBox.Text = $"0x{st.ModuleId:X8}";
        SwitchOldIdTextBox.Text = $"0x{st.ModuleId:X8}";
    }

    private void BrowseEspb_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "ESPB Modules (*.espb)|*.espb|All Files (*.*)|*.*",
            Title = "Select ESPB Bytecode Module"
        };
        if (!string.IsNullOrWhiteSpace(_loadedEspbPath) && File.Exists(_loadedEspbPath))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_loadedEspbPath);
        }
        if (dialog.ShowDialog() == true)
        {
            SetEspbFile(dialog.FileName, saveSettings: true);
        }
    }

    private void SetEspbFile(string path, bool saveSettings)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 4)
            {
                Log($"Invalid .espb file (smaller than 4 bytes): {path}");
                return;
            }
            _loadedEspbBytes = bytes;
            _loadedEspbCrc = EspbCtlCrc32.Compute(bytes);
            _loadedEspbPath = path;
            EspbFileTextBox.Text = path;
            EspbInfoText.Text = $"{bytes.Length} B | CRC32: 0x{_loadedEspbCrc:X8}";
            UploadProgressBar.Value = 0;
            if (saveSettings)
            {
                SaveDeviceSettings();
            }
        }
        catch (Exception ex)
        {
            Log($"Failed to read .espb file: {ex.Message}");
        }
    }

    private async void UploadFlash_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedEspbBytes is null || _loadedEspbBytes.Length < 4)
        {
            Log("Select an .espb file first.");
            return;
        }
        if (!TryReadModuleIdentity(out uint moduleId, out uint version))
        {
            return;
        }

        EspbManifestEntry? upsertEntry = null;
        if (AutoUpsertCheck.IsChecked == true)
        {
            upsertEntry = TryBuildManifestEntry(moduleId, version, _loadedEspbCrc);
            if (upsertEntry is null)
            {
                return;
            }
        }

        byte[] data = _loadedEspbBytes;
        UploadProgressBar.Value = 0;
        var progress = new Progress<double>(p => UploadProgressBar.Value = Math.Clamp(p * 100.0, 0, 100));

        await RunOperationAsync("Upload", async (client, ct) =>
        {
            Log($"Uploading 0x{moduleId:X8} v{version} ({data.Length} B) to Flash...");
            uint deviceCrc = await client.UploadFlashModuleAsync(moduleId, version, data, uploadFlags: 0, progress: progress, ct: ct);
            Log($"UPLOAD OK: 0x{moduleId:X8} CRC32=0x{deviceCrc:X8}");
            SwitchNewIdTextBox.Text = $"0x{moduleId:X8}";
            if (upsertEntry is not null)
            {
                var entryWithCrc = new EspbManifestEntry
                {
                    ModuleId = upsertEntry.ModuleId,
                    ModuleVersion = upsertEntry.ModuleVersion,
                    SourceCrc32 = deviceCrc,
                    Order = upsertEntry.Order,
                    Role = upsertEntry.Role,
                    ExecPolicy = upsertEntry.ExecPolicy,
                    SourceMode = upsertEntry.SourceMode,
                    Flags = upsertEntry.Flags,
                    MaxBootAttempts = upsertEntry.MaxBootAttempts,
                    DependsOn = upsertEntry.DependsOn,
                    EntryName = upsertEntry.EntryName,
                    DeinitName = upsertEntry.DeinitName,
                };
                await client.UpsertManifestAsync(entryWithCrc, ct);
                Log($"UPSERT OK: 0x{moduleId:X8} ({entryWithCrc.Role}, {entryWithCrc.ExecPolicy})");
            }
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void UpsertManifest_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadModuleIdentity(out uint moduleId, out uint version))
        {
            return;
        }
        uint crc = _loadedEspbCrc;
        var existing = _modules.FirstOrDefault(m => m.ModuleId == moduleId);
        if (existing is not null)
        {
            crc = existing.Status.SourceCrc32;
        }
        else if (_loadedEspbBytes is null)
        {
            Log($"Module 0x{moduleId:X8} is not on device; select its .espb file to compute CRC32.");
            return;
        }

        var entry = TryBuildManifestEntry(moduleId, version, crc);
        if (entry is null)
        {
            return;
        }

        await RunOperationAsync("Upsert", async (client, ct) =>
        {
            await client.UpsertManifestAsync(entry, ct);
            Log($"UPSERT OK: 0x{entry.ModuleId:X8} v{entry.ModuleVersion} ({entry.Role}, {entry.ExecPolicy}, flags={entry.Flags})");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void RunRam_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedEspbBytes is null || _loadedEspbBytes.Length < 4)
        {
            Log("Select an .espb file first.");
            return;
        }
        if (!TryReadModuleIdentity(out uint moduleId, out uint version))
        {
            return;
        }
        uint[] deps;
        IReadOnlyList<EspbCtlArg> args;
        try
        {
            deps = DeviceManagerParsers.ParseIdList(DependsOnTextBox.Text, EspbCtlConstants.MaxDeps, "Depends On");
            args = DeviceManagerParsers.ParseArgs(RunArgsTextBox.Text);
        }
        catch (FormatException ex)
        {
            Log(ex.Message);
            return;
        }

        var spec = new EspbMemorySpec
        {
            ModuleId = moduleId,
            ModuleVersion = version,
            Role = SelectedRole(),
            ExecPolicy = SelectedExecPolicy(),
            DependsOn = deps,
            EntryName = EntryNameTextBox.Text.Trim(),
            DeinitName = DeinitNameTextBox.Text.Trim(),
        };
        if (string.IsNullOrEmpty(spec.EntryName))
        {
            Log("Entry Name cannot be empty.");
            return;
        }

        byte[] data = _loadedEspbBytes;
        UploadProgressBar.Value = 0;
        var progress = new Progress<double>(p => UploadProgressBar.Value = Math.Clamp(p * 100.0, 0, 100));

        await RunOperationAsync("RAM Run", async (client, ct) =>
        {
            Log($"Streaming RAM module 0x{moduleId:X8} ({data.Length} B, {spec.Role}, {spec.ExecPolicy})...");
            ulong ret = await client.RunRamModuleAsync(spec, data, args, progress, ct);
            Log($"RAM_COMMIT_RUN OK: 0x{moduleId:X8} -> {DeviceManagerParsers.FormatReturnValue(ret)}");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void StartSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ModulesGrid.SelectedItem is not ModuleRowViewModel row)
        {
            Log("Select a module row first.");
            return;
        }
        IReadOnlyList<EspbCtlArg> args;
        try
        {
            args = DeviceManagerParsers.ParseArgs(RunArgsTextBox.Text);
        }
        catch (FormatException ex)
        {
            Log(ex.Message);
            return;
        }
        await RunOperationAsync("Start", async (client, ct) =>
        {
            ulong ret = await client.StartModuleAsync(row.ModuleId, args, ct);
            Log($"START OK: 0x{row.ModuleId:X8} -> {DeviceManagerParsers.FormatReturnValue(ret)}");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void StopSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ModulesGrid.SelectedItem is not ModuleRowViewModel row)
        {
            Log("Select a module row first.");
            return;
        }
        var flags = EspbTransitionFlags.None;
        if (CascadeCheck.IsChecked == true) flags |= EspbTransitionFlags.Cascade;
        if (PersistCheck.IsChecked == true) flags |= EspbTransitionFlags.Persist;
        await RunOperationAsync("Stop", async (client, ct) =>
        {
            await client.StopModuleAsync(row.ModuleId, flags, ct);
            Log($"STOP OK: 0x{row.ModuleId:X8} (flags={flags})");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void StopAll_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show("Stop all active modules on the device?", "Confirm Stop All",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        await RunOperationAsync("Stop All", async (client, ct) =>
        {
            await client.StopAllAsync(ct);
            Log("STOP_ALL OK.");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void RunSequence_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync("Run Sequence", async (client, ct) =>
        {
            uint executed = await client.RunSequenceAsync(ct);
            Log($"RUN_SEQUENCE OK: executed={executed}");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void ToggleEnabled_Click(object sender, RoutedEventArgs e)
    {
        await ToggleFlagOnSelectedAsync(EspbEntryFlags.Enabled);
    }

    private async void ToggleAutoStart_Click(object sender, RoutedEventArgs e)
    {
        await ToggleFlagOnSelectedAsync(EspbEntryFlags.AutoStart);
    }

    private async void ToggleQuarantine_Click(object sender, RoutedEventArgs e)
    {
        await ToggleFlagOnSelectedAsync(EspbEntryFlags.Quarantine);
    }

    private async void AbortSession_Click(object sender, RoutedEventArgs e)
    {
        await RunOperationAsync("Abort Session", async (client, ct) =>
        {
            var status = await client.GetStatusAsync(ct);
            switch (status.SessionState)
            {
                case EspbCtlSessionState.FlashUpload:
                    await client.AbortFlashUploadAsync(ct);
                    Log($"ABORT OK: Flash upload session ({status.UploadReceivedBytes} B discarded).");
                    break;
                case EspbCtlSessionState.RamUpload:
                    await client.AbortRamUploadAsync(ct);
                    Log($"ABORT OK: RAM upload session ({status.UploadReceivedBytes} B discarded).");
                    break;
                default:
                    Log("No active upload session to abort (SessionState=Idle).");
                    break;
            }
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async Task ToggleFlagOnSelectedAsync(EspbEntryFlags flag)
    {
        if (ModulesGrid.SelectedItem is not ModuleRowViewModel row)
        {
            Log("Select a module row first.");
            return;
        }
        bool isSet = row.Status.Flags.HasFlag(flag);
        var setMask = isSet ? EspbEntryFlags.None : flag;
        var clearMask = isSet ? flag : EspbEntryFlags.None;
        await RunOperationAsync("Set Flags", async (client, ct) =>
        {
            await client.SetModuleFlagsAsync(row.ModuleId, setMask, clearMask, ct);
            Log($"SET_FLAGS OK: 0x{row.ModuleId:X8} {(isSet ? "-" : "+")}{flag}");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ModulesGrid.SelectedItem is not ModuleRowViewModel row)
        {
            Log("Select a module row first.");
            return;
        }
        var flags = EspbRemoveFlags.None;
        if (RemoveAotCheck.IsChecked == true) flags |= EspbRemoveFlags.AotCache;
        if (CascadeCheck.IsChecked == true) flags |= EspbRemoveFlags.Cascade;

        var answer = MessageBox.Show(
            $"Remove module 0x{row.ModuleId:X8} from device?\nFlags: {flags}",
            "Confirm Remove",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        await RunOperationAsync("Remove", async (client, ct) =>
        {
            await client.RemoveModuleAsync(row.ModuleId, flags, ct);
            Log($"REMOVE OK: 0x{row.ModuleId:X8} (flags={flags})");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void CallExport_Click(object sender, RoutedEventArgs e)
    {
        if (!DeviceManagerParsers.TryParseUInt32(CallModuleIdTextBox.Text, out uint moduleId))
        {
            Log("Invalid Module ID for Call Export.");
            return;
        }
        string exportName = CallExportNameTextBox.Text.Trim();
        if (string.IsNullOrEmpty(exportName))
        {
            Log("Enter an export function name.");
            return;
        }
        IReadOnlyList<EspbCtlArg> args;
        try
        {
            args = DeviceManagerParsers.ParseArgs(CallArgsTextBox.Text);
        }
        catch (FormatException ex)
        {
            Log(ex.Message);
            return;
        }

        await RunOperationAsync("Call Export", async (client, ct) =>
        {
            ulong ret = await client.CallExportAsync(moduleId, exportName, args, ct);
            string formatted = DeviceManagerParsers.FormatReturnValue(ret);
            CallResultTextBox.Text = $"Result: {formatted}";
            Log($"CALL_EXPORT OK: 0x{moduleId:X8}.{exportName}() -> {formatted}");
        });
    }

    private async void SwitchModule_Click(object sender, RoutedEventArgs e)
    {
        if (!DeviceManagerParsers.TryParseUInt32(SwitchOldIdTextBox.Text, out uint oldId))
        {
            Log("Invalid Old Module ID.");
            return;
        }
        if (!DeviceManagerParsers.TryParseUInt32(SwitchNewIdTextBox.Text, out uint newId))
        {
            Log("Invalid New Module ID.");
            return;
        }
        IReadOnlyList<EspbCtlArg> args;
        try
        {
            args = DeviceManagerParsers.ParseArgs(SwitchArgsTextBox.Text);
        }
        catch (FormatException ex)
        {
            Log(ex.Message);
            return;
        }
        var flags = BuildTransitionFlags(includeStopOthers: false);
        await RunOperationAsync("Switch", async (client, ct) =>
        {
            ulong ret = await client.SwitchModuleAsync(oldId, newId, flags, args, ct);
            Log($"SWITCH OK: 0x{oldId:X8} -> 0x{newId:X8} (flags={flags}) -> {DeviceManagerParsers.FormatReturnValue(ret)}");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private void UseSelectedForSet_Click(object sender, RoutedEventArgs e)
    {
        var ids = ModulesGrid.SelectedItems
            .OfType<ModuleRowViewModel>()
            .Select(r => $"0x{r.ModuleId:X8}")
            .ToArray();
        if (ids.Length == 0)
        {
            Log("Select one or more rows in the module table first.");
            return;
        }
        ActivateSetIdsTextBox.Text = string.Join(", ", ids);
    }

    private async void ActivateSet_Click(object sender, RoutedEventArgs e)
    {
        uint[] targetIds;
        try
        {
            targetIds = DeviceManagerParsers.ParseIdList(ActivateSetIdsTextBox.Text, byte.MaxValue, "Activate Set");
        }
        catch (FormatException ex)
        {
            Log(ex.Message);
            return;
        }
        var flags = BuildTransitionFlags(includeStopOthers: true);
        await RunOperationAsync("Activate Set", async (client, ct) =>
        {
            var (started, stopped) = await client.ActivateSetAsync(targetIds, flags, ct);
            Log($"ACTIVATE_SET OK: started={started}, stopped={stopped} (targets={targetIds.Length}, flags={flags})");
            await RefreshDeviceStateAsync(client, ct);
        });
    }

    private async void Reboot_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            "Reboot the connected ESP32 device?\nPersisted AUTO_START modules will run on boot.",
            "Confirm Reboot",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        await RunOperationAsync("Reboot", async (client, ct) =>
        {
            await client.RebootAsync(ct);
            ConnectionBadgeText.Text = "Rebooting...";
            ConnectionBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F));
            Log("REBOOT acknowledged. Waiting for device to come back online (max 35s)...");
            await Task.Delay(800, ct);
            var deadline = DateTime.UtcNow.AddSeconds(35);
            bool backOnline = false;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await client.PingAsync(ct);
                    backOnline = true;
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    await Task.Delay(350, ct);
                }
            }
            if (backOnline)
            {
                Log("Device is back online! Refreshing state...");
                await RefreshDeviceStateAsync(client, ct);
            }
            else
            {
                Log("Timed out waiting for device after reboot. Click Refresh when ready.");
            }
        });
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        LogTextBox.Clear();
    }

    private bool TryReadModuleIdentity(out uint moduleId, out uint version)
    {
        version = 1;
        if (!DeviceManagerParsers.TryParseUInt32(ModuleIdTextBox.Text, out moduleId))
        {
            Log("Invalid Module ID. Use hex (e.g. 0x2101) or decimal.");
            return false;
        }
        if (!DeviceManagerParsers.TryParseUInt32(ModuleVersionTextBox.Text, out version) || version == 0)
        {
            Log("Module version must be a positive integer.");
            return false;
        }
        return true;
    }

    private EspbManifestEntry? TryBuildManifestEntry(uint moduleId, uint version, uint crc32)
    {
        if (!ushort.TryParse(OrderTextBox.Text.Trim(), out ushort order))
        {
            Log("Order must be between 0 and 65535.");
            return null;
        }
        if (!byte.TryParse(MaxBootAttemptsTextBox.Text.Trim(), out byte maxBootAttempts))
        {
            Log("MaxBootAttempts must be between 0 and 255.");
            return null;
        }
        string entryName = EntryNameTextBox.Text.Trim();
        if (string.IsNullOrEmpty(entryName))
        {
            Log("Entry Name cannot be empty.");
            return null;
        }
        uint[] deps;
        try
        {
            int maxDeps = _lastCaps is not null ? (int)Math.Min(_lastCaps.MaxDeps, EspbCtlConstants.MaxDeps) : EspbCtlConstants.MaxDeps;
            deps = DeviceManagerParsers.ParseIdList(DependsOnTextBox.Text, maxDeps, "Depends On");
        }
        catch (FormatException ex)
        {
            Log(ex.Message);
            return null;
        }

        var flags = EspbEntryFlags.None;
        if (EntryEnabledCheck.IsChecked == true) flags |= EspbEntryFlags.Enabled;
        if (EntryAutoStartCheck.IsChecked == true) flags |= EspbEntryFlags.AutoStart;
        if (EntryQuarantineCheck.IsChecked == true) flags |= EspbEntryFlags.Quarantine;

        return new EspbManifestEntry
        {
            ModuleId = moduleId,
            ModuleVersion = version,
            SourceCrc32 = crc32,
            Order = order,
            Role = SelectedRole(),
            ExecPolicy = SelectedExecPolicy(),
            SourceMode = SelectedSourceMode(),
            Flags = flags,
            MaxBootAttempts = maxBootAttempts,
            DependsOn = deps,
            EntryName = entryName,
            DeinitName = DeinitNameTextBox.Text.Trim(),
        };
    }

    private EspbModuleRole SelectedRole() =>
        RoleComboBox.SelectedIndex == 1 ? EspbModuleRole.Oneshot : EspbModuleRole.Resident;

    private EspbExecPolicy SelectedExecPolicy() => ExecPolicyComboBox.SelectedIndex switch
    {
        1 => EspbExecPolicy.Interp,
        2 => EspbExecPolicy.Jit,
        3 => EspbExecPolicy.AotXipOnly,
        4 => EspbExecPolicy.AotForceRecompile,
        _ => EspbExecPolicy.Auto,
    };

    private EspbSourceMode SelectedSourceMode() =>
        SourceModeComboBox.SelectedIndex == 1 ? EspbSourceMode.RamCopy : EspbSourceMode.MmapZeroCopy;

    private EspbTransitionFlags BuildTransitionFlags(bool includeStopOthers)
    {
        var flags = EspbTransitionFlags.None;
        if (PersistCheck.IsChecked == true) flags |= EspbTransitionFlags.Persist;
        if (RollbackCheck.IsChecked == true) flags |= EspbTransitionFlags.Rollback;
        if (CascadeCheck.IsChecked == true) flags |= EspbTransitionFlags.Cascade;
        if (includeStopOthers && StopOthersCheck.IsChecked == true) flags |= EspbTransitionFlags.StopOthers;
        return flags;
    }

    private void LogCtlException(string title, EspbCtlException ex)
    {
        Log($"{title} error: {ex.Message}");
        if (ex.TransitionReport is { } tr)
        {
            string active = tr.ActiveIds.Length == 0
                ? "none"
                : string.Join(", ", tr.ActiveIds.Select(id => $"0x{id:X8}"));
            Log($"  Transition diagnostics: orig={tr.OriginalStatus}, rollbackAttempted={tr.RollbackAttempted}, rollbackOk={tr.RollbackOk}, failed=0x{tr.FailedModuleId:X8}, active=[{active}]");
        }
        if (ex.Hint is { } hint)
        {
            Log($"  Hint: {hint}");
        }
    }

    private void Log(string message)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }
        Dispatcher.Invoke(() =>
        {
            LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            LogTextBox.ScrollToEnd();
        });
    }
}
