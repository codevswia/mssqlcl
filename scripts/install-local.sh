#!/usr/bin/env sh
# Offline installer for mssqlcl on Linux and macOS from an extracted release archive.
# Copies mssqlcl to ~/.local/bin (or --install-dir <path>) and sets executable permissions.

set -eu

SCRIPT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
INSTALL_DIR="${HOME}/.local/bin"
SOURCE_DIR="$SCRIPT_DIR"

while [ $# -gt 0 ]; do
  case "$1" in
    --install-dir)
      INSTALL_DIR="$2"
      shift 2
      ;;
    --source-dir)
      SOURCE_DIR="$2"
      shift 2
      ;;
    -h|--help)
      echo "Usage: $0 [--install-dir <dir>] [--source-dir <dir>]"
      exit 0
      ;;
    *)
      echo "ERROR: Unknown argument: $1" >&2
      exit 1
      ;;
  esac
done

echo "[1/4] Checking package files in '$SOURCE_DIR'..."
BIN_SOURCE="$SOURCE_DIR/mssqlcl"
if [ ! -f "$BIN_SOURCE" ]; then
  echo "ERROR: 'mssqlcl' binary not found in '$SOURCE_DIR'. Extract the full release archive first." >&2
  exit 1
fi

mkdir -p "$INSTALL_DIR"
TARGET_BIN="$INSTALL_DIR/mssqlcl"

echo "[2/4] Installing binary to '$INSTALL_DIR'..."
if [ "$SOURCE_DIR" != "$INSTALL_DIR" ]; then
  cp -f "$BIN_SOURCE" "$TARGET_BIN"
  chmod +x "$TARGET_BIN"
  for doc in README.md LICENSE; do
    if [ -f "$SOURCE_DIR/$doc" ]; then
      cp -f "$SOURCE_DIR/$doc" "$INSTALL_DIR/$doc"
    fi
  done
else
  chmod +x "$TARGET_BIN"
  echo "      Source and target directories are the same; keeping files in place."
fi

# Remove macOS Gatekeeper quarantine attribute if present.
if [ "$(uname -s)" = "Darwin" ] && command -v xattr >/dev/null 2>&1; then
  xattr -d com.apple.quarantine "$TARGET_BIN" >/dev/null 2>&1 || true
fi

echo "[3/4] Checking PATH..."
case ":$PATH:" in
  *":$INSTALL_DIR:"*)
    echo "      '$INSTALL_DIR' is already in PATH."
    ;;
  *)
    echo "      WARNING: '$INSTALL_DIR' is not in your PATH."
    echo "      Add it by appending this line to your shell profile (~/.bashrc or ~/.zshrc):"
    echo "        export PATH=\"\$PATH:$INSTALL_DIR\""
    ;;
esac

echo "[4/4] Verifying installation..."
VER="$("$TARGET_BIN" --version)"
echo "      Verified: $VER"
echo ""
echo "Installation complete. Restart your IDE/terminal if it was already open."
cat <<'EOF'
Example MCP client configuration:
{
  "mcpServers": {
    "mssqlcl": {
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
EOF
