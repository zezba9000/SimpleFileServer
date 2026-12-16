#!/bin/sh
set -eu
cd "$(dirname "$0")"

for rid in osx-x64 osx-arm64; do
    echo "Publishing $rid..."
    dotnet publish SimpleFileServer/SimpleFileServer.csproj -c Release -r "$rid" --self-contained true -p:PublishProfile=Desktop
done
