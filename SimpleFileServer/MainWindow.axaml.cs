using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace SimpleFileServer;

public partial class MainWindow : Window
{
    private sealed record ListenAddress(string Label, IPAddress? Address)
    {
        public override string ToString() => Address is null ? Label : $"{Label} ({Address})";
    }

    private readonly ObservableCollection<SharedRoot> _roots = [];
    private readonly IPAddress? _preferredAddress;
    private FileServer? _server;
    private CancellationTokenSource? _discovery;
    private bool _busy;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        Title += $" v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        Folders.ItemsSource = _roots;
        Addresses.Items.Add(new ListenAddress("All network interfaces", null));
        Addresses.Items.Add(new ListenAddress("This computer only", IPAddress.Loopback));
        Addresses.SelectedIndex = 0;
        try
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => (n.Name, Properties: n.GetIPProperties()))
                .OrderByDescending(n => n.Properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));
            foreach (var adapter in adapters)
            {
                foreach (var ip in adapter.Properties.UnicastAddresses)
                {
                    if (ip.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    _preferredAddress ??= ip.Address;
                    Addresses.Items.Add(new ListenAddress(adapter.Name, ip.Address));
                }
            }
        }
        catch (NetworkInformationException ex)
        {
            ShowError(ex.Message);
        }
        if (!Design.IsDesignMode)
        {
            try
            {
                foreach (var root in SharedFolderStore.CurrentUser.Load())
                    _roots.Add(root);
            }
            catch (Exception ex)
            {
                ShowError($"Could not restore shared folders: {ex.Message}");
            }
        }
        Addresses.SelectionChanged += (_, _) => UpdateControls();
        ForwardPort.IsCheckedChanged += (_, _) => UpdateAccessNote();
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool running = _server != null;
        bool editable = !running && !_busy;
        Addresses.IsEnabled = Port.IsEnabled = AddFolders.IsEnabled = Folders.IsEnabled = editable;
        EmptyState.IsVisible = _roots.Count == 0;
        ToggleServer.IsEnabled = !_busy && _roots.Count > 0;
        ToggleServer.Content = running ? "Stop server" : "Start server";
        StatusText.Text = _busy ? (running ? "Stopping…" : "Starting…") : (running ? "Running" : "Stopped");
        StatusBadge.Background = Brush.Parse(running ? "#DDF6EA" : "#E6EAF1");
        StatusDot.Fill = Brush.Parse(running ? "#149463" : "#76859B");
        StatusText.Foreground = Brush.Parse(running ? "#126743" : "#4E607A");
        ServerLinks.IsVisible = running && !_busy;
        var address = (Addresses.SelectedItem as ListenAddress)?.Address;
        ForwardPort.IsEnabled = editable && !IPAddress.Loopback.Equals(address);
        if (IPAddress.Loopback.Equals(address))
            ForwardPort.IsChecked = false;
        var shareAddress = address ?? _preferredAddress ?? IPAddress.Loopback;
        ServerUrl.Text = _server is null ? null : new UriBuilder(_server.Url) { Host = shareAddress.ToString() }.Uri.AbsoluteUri;
        CopyUrl.Content = "Copy URL";
        UpdateAccessNote();
        UpdateRouterStatus();
    }

    private void UpdateAccessNote()
    {
        var address = (Addresses.SelectedItem as ListenAddress)?.Address;
        AccessNote.Text = ForwardPort.IsChecked == true
            ? "Forwarding can expose all shared files to the internet without a password or encryption."
            : IPAddress.Loopback.Equals(address)
            ? "Only apps on this computer can browse and download the shared files."
            : "Anyone who can reach the server can download your files. No password or encryption.";
    }

    private void UpdateRouterStatus()
    {
        var router = _server?.Forwarding;
        RouterStatus.IsVisible = router != null;
        if (router != null)
            RouterStatus.Text = router.RenewalError is { } error
                ? $"Could not renew router forwarding: {error}"
                : $"Router address: {router.Url}";
    }

    private void ShowError(string? message)
    {
        ErrorMessage.Text = message;
        ErrorMessage.IsVisible = message != null;
    }

    private void SaveFolders()
    {
        try
        {
            SharedFolderStore.CurrentUser.Save(_roots);
        }
        catch (Exception ex)
        {
            ShowError($"Could not save shared folders: {ex.Message}");
        }
    }

    private async void AddFoldersClicked(object? sender, RoutedEventArgs e)
    {
        ShowError(null);
        int previousCount = _roots.Count;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose folders to share",
                AllowMultiple = true
            });
            foreach (var folder in folders)
            {
                using (folder)
                {
                    var path = folder.TryGetLocalPath();
                    if (path == null)
                    {
                        ShowError("Choose a folder with a local filesystem path.");
                        continue;
                    }
                    if (SharedRoot.Create(path, _roots) is { } root)
                        _roots.Add(root);
                }
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        if (_roots.Count != previousCount)
            SaveFolders();
        UpdateControls();
    }

    private void RemoveClicked(object? sender, RoutedEventArgs e)
    {
        ShowError(null);
        if (sender is Button { DataContext: SharedRoot root } && _roots.Remove(root))
            SaveFolders();
        UpdateControls();
    }

    private async void ToggleServerClicked(object? sender, RoutedEventArgs e) => await ToggleServerAsync();

    private async Task ToggleServerAsync()
    {
        ShowError(null);
        _busy = true;
        UpdateControls();
        try
        {
            if (_server is { } server)
            {
                _server = null;
                if (server.Forwarding != null)
                    server.Forwarding.Changed -= UpdateRouterStatus;
                await server.DisposeAsync();
            }
            else if (int.TryParse(Port.Text, out var port) && port is >= 1 and <= 65535 &&
                     Addresses.SelectedItem is ListenAddress endpoint)
            {
                _server = await FileServer.StartAsync(_roots, endpoint.Address, port);
                if (!_closing && ForwardPort.IsChecked == true)
                    await ForwardPortAsync(_server, endpoint.Address, port);
            }
            else
            {
                ShowError("Enter a port between 1 and 65535.");
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _busy = false;
            UpdateControls();
            if (_closing)
                Dispatcher.UIThread.Post(Close);
        }
    }

    private async Task ForwardPortAsync(FileServer server, IPAddress? address, int port)
    {
        StatusText.Text = "Forwarding…";
        using var discovery = new CancellationTokenSource();
        _discovery = discovery;
        try
        {
            server.Forwarding = await RouterPort.OpenAsync(address, port, discovery.Token);
            server.Forwarding.Changed += UpdateRouterStatus;
        }
        catch (Exception ex) when (!_closing)
        {
            var reason = ex is Open.Nat.NatDeviceNotFoundException
                ? "No compatible UPnP or NAT-PMP router found."
                : ex.Message;
            ShowError($"Server running, but port forwarding failed. {reason}");
        }
        finally
        {
            _discovery = null;
        }
    }

    private async void CopyUrlClicked(object? sender, RoutedEventArgs e)
    {
        if (ServerUrl.Text is not { } url || Clipboard == null) return;
        try
        {
            await Clipboard.SetTextAsync(url);
            CopyUrl.Content = "Copied";
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void OpenUrlClicked(object? sender, RoutedEventArgs e)
    {
        if (ServerUrl.Text is not { } url) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || (!_busy && _server == null)) return;
        e.Cancel = true;
        _closing = true;
        IsEnabled = false;
        _discovery?.Cancel();
        if (!_busy)
            await ToggleServerAsync();
    }
}