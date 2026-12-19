# Source this when drive C: has no free space: keeps NuGet packages and temp files on the project drive.
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -W 2>/dev/null || pwd)"
export NUGET_PACKAGES="$ROOT/.build-cache/nuget"
export NUGET_HTTP_CACHE_PATH="$ROOT/.build-cache/http"
export NUGET_SCRATCH="$ROOT/.build-cache/temp/NuGetScratch"
export TEMP="$ROOT/.build-cache/temp"
export TMP="$ROOT/.build-cache/temp"
export DOTNET_CLI_HOME="$ROOT/.build-cache/dotnet-home"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
