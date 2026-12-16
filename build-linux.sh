#!/bin/sh
set -eu
cd "$(dirname "$0")"

for rid in linux-x64 linux-arm64; do
    echo "Publishing $rid..."
    dotnet publish SimpleFileServer/SimpleFileServer.csproj -c Release -r "$rid" --self-contained true -p:PublishProfile=Desktop
done
