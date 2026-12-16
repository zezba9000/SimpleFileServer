# Simple File Server

A read-only HTTP file server with an Avalonia desktop window. Run it with the .NET 10 SDK:

```sh
dotnet run --project SimpleFileServer
```

## Release builds

Run the script for your target platform from the repository root:

- Windows: `.\build-windows.bat`
- macOS: `sh build-macos.sh`
- Linux: `sh build-linux.sh`

Each script publishes self-contained **Release** builds for both x64 and ARM64
under `publish/<runtime>/`. Windows produces `SimpleFileServer.exe`, macOS produces
`Simple File Server.app`, and Linux produces `SimpleFileServer`. The macOS bundle
is not Developer ID signed or notarized. When copying a build from Windows to
macOS or Linux, restore the executable bit with `chmod +x` if needed.

## Sharing folders

Choose **Add folders**, select one or more directories, then choose **Start server**.
Open the displayed URL in a browser to see all shared roots. Folders with the same
name get distinct labels, such as `Docs` and `Docs (2)`. Stop the server to change
the selection, address, or port.

The app saves folder paths and labels when you add or remove folders. On Windows
they're stored in `%LOCALAPPDATA%\SimpleFileServer\shares.json`. Reopening the app
restores the list without starting the server or enabling router forwarding.
If a saved folder is offline, reconnect it or remove it before starting.

By default the server listens on **all network interfaces** on port `8080`
(IPv4 and IPv6 where available). The displayed URL uses one local IPv4 address,
but clients can use any reachable address or hostname for this computer. Firewall
and router rules still apply. To restrict access, select **This computer only**
or a specific adapter address before starting.

**Anyone who can reach the server can download the shared contents.**
There is no authentication or encryption. Choose
folders carefully: hidden files are included. Symbolic links, junctions, and other
reparse points are skipped.

## Optional router forwarding

Check **Forward port on router (UPnP / NAT-PMP)** before starting to request a
TCP port mapping. This is off by default and unavailable for **This computer only**.
The checkbox is locked while the server runs. Stop the server to change it.

If the router accepts the request, **Router address** shows its reported external
address and assigned port, which can differ from the local port. This can make
the shares publicly accessible. It does not change firewall rules or guarantee
internet access through a second router or carrier-grade NAT. If forwarding fails,
the HTTP server keeps running and the window shows the error.

The app renews timed leases and requests removal when stopped or closed. Some
routers only support permanent mappings; check the router after an unexpected exit.

## HTTP and agent access

Start at `/?format=json`. Each listing has a `path` and an `entries` array. Each
entry has `name`, `path`, `isDirectory`, `size` (bytes for files), `modifiedUtc`,
and links relative to the server origin:

- `url` opens the folder in a browser or downloads the file.
- `jsonUrl` lists the folder as JSON, or is `null` for files.
- `downloadUrl` downloads a file or streams a folder as a ZIP.

Follow these links directly, or use `path` on `/` with a slash-separated path
starting at the root label. Use the exact name and case shown in the listing.
For example, with a shared folder called `Docs`:

```text
/?format=json
/?path=Docs/Meeting%20notes&format=json
/?path=Docs/Meeting%20notes/report.pdf
/?path=Docs/Meeting%20notes&download=1
```

URL-encode special characters in names (`%23` for `#`, `%2B` for `+`, `%26` for `&`).
Only `GET` and `HEAD` are supported. File downloads support byte ranges.

Run the HTTP integration tests with `dotnet test SimpleFileServer.slnx`.
