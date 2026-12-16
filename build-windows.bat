@echo off
setlocal
for %%R in (win-x64 win-arm64) do (
    echo Publishing %%R...
    dotnet publish "%~dp0SimpleFileServer\SimpleFileServer.csproj" -c Release -r %%R --self-contained true -p:PublishProfile=Desktop
    if errorlevel 1 exit /b 1
)
