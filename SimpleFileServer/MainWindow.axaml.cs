using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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
    private bool _busy;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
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
        Addresses.SelectionChanged += (_, _) => UpdateControls();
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
        StatusText.Text = running ? "Running" : "Stopped";
        StatusBadge.Background = Brush.Parse(running ? "#DDF6EA" : "#E6EAF1");
        StatusDot.Fill = Brush.Parse(running ? "#149463" : "#76859B");
        StatusText.Foreground = Brush.Parse(running ? "#126743" : "#4E607A");
        ServerLinks.IsVisible = running && !_busy;
        var address = (Addresses.SelectedItem as ListenAddress)?.Address;
        var shareAddress = address ?? _preferredAddress ?? IPAddress.Loopback;
        ServerUrl.Text = _server is null ? null : new UriBuilder(_server.Url) { Host = shareAddress.ToString() }.Uri.AbsoluteUri;
        CopyUrl.Content = "Copy URL";
        AccessNote.Text = IPAddress.Loopback.Equals(address)
            ? "Only apps on this computer can browse and download the shared files."
            : "Anyone who can reach the server can download your files. No password or encryption.";
    }

    private void ShowError(string? message)
    {
        ErrorMessage.Text = message;
        ErrorMessage.IsVisible = message != null;
    }

    private async void AddFoldersClicked(object? sender, RoutedEventArgs e)
    {
        ShowError(null);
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
        UpdateControls();
    }

    private void RemoveClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SharedRoot root })
            _roots.Remove(root);
        ShowError(null);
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
                await server.DisposeAsync();
            }
            else if (int.TryParse(Port.Text, out var port) && port is >= 1 and <= 65535 &&
                     Addresses.SelectedItem is ListenAddress endpoint)
            {
                _server = await FileServer.StartAsync(_roots, endpoint.Address, port);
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
        if (!_busy)
            await ToggleServerAsync();
    }
}