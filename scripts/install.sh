#!/usr/bin/env sh
# Cross-platform online/offline installer for mssqlcl on Linux and macOS (no .NET SDK required).
#
# Usage:
#   curl -fsSL https://raw.githubusercontent.com/codevswia/mssqlcl/main/scripts/install.sh | sh
#   sh scripts/install.sh --version v1.0.0
#   sh scripts/install.sh --local ./mssqlcl-v1.0.0-linux-x64.tar.gz
#   sh scripts/install.sh --from-source
#   sh scripts/install.sh --from-source --self-contained

set -eu

REPO="codevswia/mssqlcl"
VERSION="latest"
LOCAL_ARCHIVE=""
FROM_SOURCE=0
SELF_CONTAINED=0
INSTALL_DIR="${HOME}/.local/bin"

while [ $# -gt 0 ]; do
  case "$1" in
    --version|-v)
      VERSION="$2"
      shift 2
      ;;
    --local|-l)
      LOCAL_ARCHIVE="$2"
      shift 2
      ;;
    --from-source)
      FROM_SOURCE=1
      shift
      ;;
    --self-contained)
      SELF_CONTAINED=1
      shift
      ;;
    --install-dir|-d)
      INSTALL_DIR="$2"
      shift 2
      ;;
    -h|--help)
      echo "Usage: $0 [--version <tag|latest>] [--local <archive.tar.gz>] [--from-source] [--self-contained] [--install-dir <dir>]"
      exit 0
      ;;
    *)
      echo "ERROR: Unknown argument: $1" >&2
      exit 1
      ;;
  esac
done

detect_rid() {
  os="$(uname -s)"
  arch="$(uname -m)"

  case "$os" in
    Linux)  os_rid="linux" ;;
    Darwin) os_rid="osx" ;;
    *)
      echo "ERROR: Unsupported operating system '$os'. Use scripts/install.ps1 on Windows." >&2
      exit 1
      ;;
  esac

  case "$arch" in
    x86_64|amd64)   arch_rid="x64" ;;
    arm64|aarch64)  arch_rid="arm64" ;;
    *)
      echo "ERROR: Unsupported architecture '$arch'." >&2
      exit 1
      ;;
  esac

  if [ "$os_rid" = "linux" ] && [ "$arch_rid" = "arm64" ]; then
    echo "ERROR: Prebuilt linux-arm64 archive is not published yet. Install via .NET 10 SDK: dotnet tool install -g mssqlcl" >&2
    exit 1
  fi

  echo "${os_rid}-${arch_rid}"
}

sha256_file() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  elif command -v shasum >/dev/null 2>&1; then
    shasum -a 256 "$1" | awk '{print $1}'
  else
    echo ""
  fi
}

TMP_DIR="$(mktemp -d)"
cleanup() { rm -rf "$TMP_DIR"; }
trap cleanup EXIT

if [ "$FROM_SOURCE" -eq 1 ]; then
  if ! command -v dotnet >/dev/null 2>&1; then
    echo "ERROR: .NET 10 SDK is required for --from-source." >&2
    exit 1
  fi

  SCRIPT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
  REPO_ROOT="$(CDPATH= cd -- "$SCRIPT_DIR/.." && pwd)"
  PROJECT_PATH="$REPO_ROOT/src/mssqlcl/mssqlcl.csproj"
  if [ ! -f "$PROJECT_PATH" ]; then
    echo "ERROR: Could not find project file at '$PROJECT_PATH'." >&2
    exit 1
  fi

  PUBLISH_DIR="$TMP_DIR/publish"
  RID="$(detect_rid)"
  echo "[1/2] Publishing from source ($RID)..."
  if [ "$SELF_CONTAINED" -eq 1 ]; then
    dotnet publish "$PROJECT_PATH" -c Release -r "$RID" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$PUBLISH_DIR"
  else
    dotnet publish "$PROJECT_PATH" -c Release -o "$PUBLISH_DIR"
  fi

  echo "[2/2] Installing to '$INSTALL_DIR'..."
  mkdir -p "$INSTALL_DIR"
  cp -f "$PUBLISH_DIR/mssqlcl" "$INSTALL_DIR/mssqlcl"
  chmod +x "$INSTALL_DIR/mssqlcl"
  if [ "$SELF_CONTAINED" -eq 0 ]; then
    cp -f "$PUBLISH_DIR"/* "$INSTALL_DIR/" 2>/dev/null || true
    chmod +x "$INSTALL_DIR/mssqlcl"
  fi
  if [ "$(uname -s)" = "Darwin" ] && command -v xattr >/dev/null 2>&1; then
    xattr -d com.apple.quarantine "$INSTALL_DIR/mssqlcl" >/dev/null 2>&1 || true
  fi
  case ":$PATH:" in
    *":$INSTALL_DIR:"*) ;;
    *)
      echo "WARNING: '$INSTALL_DIR' is not in your PATH. Add:"
      echo "  export PATH=\"\$PATH:$INSTALL_DIR\""
      ;;
  esac
  echo "Verified: $("$INSTALL_DIR/mssqlcl" --version)"
  exit 0
fi

if [ -n "$LOCAL_ARCHIVE" ]; then
  if [ ! -f "$LOCAL_ARCHIVE" ]; then
    echo "ERROR: Local archive not found: $LOCAL_ARCHIVE" >&2
    exit 1
  fi
  ARCHIVE_PATH="$LOCAL_ARCHIVE"
  echo "[1/3] Using local archive: $ARCHIVE_PATH"
else
  RID="$(detect_rid)"
  if [ "$VERSION" = "latest" ]; then
    echo "[1/3] Resolving latest release from github.com/$REPO..."
    API_URL="https://api.github.com/repos/$REPO/releases/latest"
    TAG="$(curl -fsSL "$API_URL" | grep -m1 '"tag_name"' | sed -E 's/.*"tag_name"[[:space:]]*:[[:space:]]*"([^"]+)".*/\1/')"
    if [ -z "$TAG" ]; then
      echo "ERROR: Could not resolve latest release tag from $API_URL" >&2
      exit 1
    fi
  else
    TAG="$VERSION"
  fi

  ARCHIVE_NAME="mssqlcl-${TAG}-${RID}.tar.gz"
  BASE_URL="https://github.com/$REPO/releases/download/$TAG"
  ARCHIVE_PATH="$TMP_DIR/$ARCHIVE_NAME"
  CHECKSUMS_PATH="$TMP_DIR/checksums.txt"

  echo "[2/3] Downloading $ARCHIVE_NAME..."
  curl -fsSL "$BASE_URL/$ARCHIVE_NAME" -o "$ARCHIVE_PATH"

  if curl -fsSL "$BASE_URL/checksums.txt" -o "$CHECKSUMS_PATH" 2>/dev/null; then
    EXPECTED="$(grep "[[:space:]]${ARCHIVE_NAME}$" "$CHECKSUMS_PATH" | awk '{print $1}' | head -n1 || true)"
    ACTUAL="$(sha256_file "$ARCHIVE_PATH")"
    if [ -n "$EXPECTED" ] && [ -n "$ACTUAL" ]; then
      if [ "$EXPECTED" != "$ACTUAL" ]; then
        echo "ERROR: SHA-256 mismatch for $ARCHIVE_NAME (expected $EXPECTED, got $ACTUAL)." >&2
        exit 1
      fi
      echo "      SHA-256 verified."
    fi
  fi
fi

echo "[3/3] Extracting and installing to '$INSTALL_DIR'..."
EXTRACT_DIR="$TMP_DIR/extract"
mkdir -p "$EXTRACT_DIR"
tar -xzf "$ARCHIVE_PATH" -C "$EXTRACT_DIR"

if [ ! -f "$EXTRACT_DIR/mssqlcl" ]; then
  echo "ERROR: Extracted archive does not contain 'mssqlcl' binary." >&2
  exit 1
fi

if [ -f "$EXTRACT_DIR/install-local.sh" ]; then
  sh "$EXTRACT_DIR/install-local.sh" --source-dir "$EXTRACT_DIR" --install-dir "$INSTALL_DIR"
else
  mkdir -p "$INSTALL_DIR"
  cp -f "$EXTRACT_DIR/mssqlcl" "$INSTALL_DIR/mssqlcl"
  chmod +x "$INSTALL_DIR/mssqlcl"
  if [ "$(uname -s)" = "Darwin" ] && command -v xattr >/dev/null 2>&1; then
    xattr -d com.apple.quarantine "$INSTALL_DIR/mssqlcl" >/dev/null 2>&1 || true
  fi
  echo "Verified: $("$INSTALL_DIR/mssqlcl" --version)"
fi
