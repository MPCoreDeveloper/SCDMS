#!/usr/bin/env bash
# ============================================================================
# SCDMS — Cross-platform dev launcher (Linux / macOS)
# Builds (if needed) and starts SCDMS, then opens the browser.
# Usage:
#   ./launch.sh                       # build + run + open browser
#   ./launch.sh --no-build            # run existing build
#   ./launch.sh --port 5443           # custom port
#   ./launch.sh --trust-certificate   # also trust the self-signed localhost certificate
# ============================================================================
set -euo pipefail

NO_BUILD=false
TRUST_CERTIFICATE=false
PORT=5443
CONFIGURATION="Release"

while [[ $# -gt 0 ]]; do
    case "$1" in
        --no-build)            NO_BUILD=true; shift ;;
        --trust-certificate)   TRUST_CERTIFICATE=true; shift ;;
        --port)                PORT="$2"; shift 2 ;;
        --configuration|-c)    CONFIGURATION="$2"; shift 2 ;;
        --help|-h)
            echo "Usage: $0 [--no-build] [--port 5443] [--configuration Release] [--trust-certificate]"
            exit 0
            ;;
        *) echo "Unknown argument: $1"; exit 1 ;;
    esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$SCRIPT_DIR/../src/SCDMS/SCDMS.csproj"
URL="https://localhost:${PORT}"

echo "=== SCDMS — Sharp Core Database Management System ==="

if [[ "$NO_BUILD" = false ]]; then
    echo "[1/3] Building SCDMS ($CONFIGURATION)..."
    dotnet build "$PROJECT" -c "$CONFIGURATION" --nologo -v q
fi

echo "[2/3] Starting SCDMS on $URL ..."
export SCDMS__HTTPSPORT="$PORT"

dotnet run --project "$PROJECT" --no-build -c "$CONFIGURATION" &
APP_PID=$!

echo "[3/3] Opening browser..."
trap 'kill $APP_PID 2>/dev/null || true' EXIT INT TERM

sleep 2
READY=false
for _ in $(seq 1 40); do
    if curl -k -s -o /dev/null --connect-timeout 2 "$URL"; then
        READY=true; break
    fi
    sleep 0.5
done

if [[ "$READY" = true ]]; then
    if [[ "$TRUST_CERTIFICATE" = true ]]; then
        DATA_ROOT="${SCDMS__DataDirectory:-${XDG_DATA_HOME:-$HOME/.local/share}/SCDMS}"
        PFX="$DATA_ROOT/certs/localhost.pfx"
        KEY_FILE="$DATA_ROOT/certs/localhost.pfx.key"
        CER="$DATA_ROOT/certs/localhost.cer"
        if [[ -f "$PFX" && -f "$KEY_FILE" ]] \
            && { openssl pkcs12 -in "$PFX" -clcerts -nokeys -out "$CER" -passin "pass:$(cat "$KEY_FILE")" 2>/dev/null \
                 || openssl pkcs12 -legacy -in "$PFX" -clcerts -nokeys -out "$CER" -passin "pass:$(cat "$KEY_FILE")" 2>/dev/null; }; then
            case "$(uname)" in
                Darwin)
                    security add-trusted-cert -d -r trustRoot -k "$HOME/Library/Keychains/login.keychain-db" "$CER" \
                        && echo "Trusted $CER in the login keychain."
                    ;;
                *)
                    sudo cp "$CER" /usr/local/share/ca-certificates/scdms-localhost.crt \
                        && sudo update-ca-certificates \
                        && echo "Trusted $CER in the system CA store."
                    ;;
            esac
        else
            echo "No usable SCDMS certificate at $PFX - start SCDMS once without --trust-certificate first." >&2
        fi
    fi

    echo "SCDMS running at $URL"
    if command -v xdg-open >/dev/null 2>&1; then
        xdg-open "$URL" >/dev/null 2>&1 || true
    elif command -v open >/dev/null 2>&1; then
        open "$URL" >/dev/null 2>&1 || true
    else
        echo "Open $URL in your browser."
    fi
else
    echo "SCDMS did not respond in time. Check console output above." >&2
fi

wait "$APP_PID"
