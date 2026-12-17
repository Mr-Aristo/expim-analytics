#!/usr/bin/env bash
# Тесты -> сборка -> запуск -> браузер
set -euo pipefail
cd "$(dirname "$0")"
url=http://localhost:5080
command -v dotnet >/dev/null || { echo "Нужен .NET 10 SDK: https://dotnet.microsoft.com/download (или docker compose up --build)"; exit 1; }

dotnet test -c Release
( for _ in $(seq 60); do
    curl -fs "$url/health" >/dev/null 2>&1 && break; sleep 1
  done
  case "$(uname -s)" in
    Darwin) open "$url" ;;
    Linux)  xdg-open "$url" >/dev/null 2>&1 || true ;;
    *)      start "" "$url" ;;
  esac ) &
echo "Открываю $url. Остановить: Ctrl+C"
ASPNETCORE_URLS=$url dotnet run -c Release --no-launch-profile --project src/Expim.Web
