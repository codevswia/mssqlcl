<div align="center">

  <img src="assets/logo.svg" alt="mssqlcl logo" width="110" height="110" />

  <h1>mssqlcl</h1>

  <p>
    <strong>SQL Server MCP Server &amp; CLI with zero-config connection discovery for VS Code, Antigravity IDE, and Cursor.</strong>
  </p>

  <p>
    <a href="https://github.com/codevswia/mssqlcl/releases"><img src="https://img.shields.io/github/v/release/codevswia/mssqlcl?include_prereleases&style=flat-square&logo=github&color=0284C7" alt="Release" /></a>
    <a href="https://github.com/microsoft/winget-pkgs/tree/master/manifests/c/codevswia/mssqlcl"><img src="https://img.shields.io/winget/v/codevswia.mssqlcl?style=flat-square&logo=windows&color=0078D6&label=WinGet" alt="WinGet" /></a>
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10" />
    <img src="https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-0078D6?style=flat-square" alt="Windows | Linux | macOS" />
    <a href="https://modelcontextprotocol.io"><img src="https://img.shields.io/badge/MCP-stdio%20JSON--RPC-0EA5E9?style=flat-square" alt="MCP Protocol" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-10B981?style=flat-square" alt="MIT License" /></a>
  </p>

  <p>
    <a href="#-features">Features</a> •
    <a href="#-prerequisites">Prerequisites</a> •
    <a href="#-installation">Installation</a> •
    <a href="#-mcp-client-configuration">MCP Setup</a> •
    <a href="#-mcp-tools-reference">Tools (20)</a> •
    <a href="#-cli-usage">CLI</a> •
    <a href="#-security">Security</a>
  </p>

</div>

---

Configure your SQL Server connections **once** in **VS Code**, **Antigravity IDE** (`ms-mssql.mssql`), or via `mssqlcl conn save`, and expose them safely to any MCP-compatible AI client (**Antigravity**, **Claude Desktop**, **Claude Code**, **Cursor**, etc.) over `stdio`.

```mermaid
flowchart LR
    Client["AI Client<br/>(Antigravity / VS Code / Cursor / Claude)"] <-->|"stdio<br/>JSON-RPC 2.0"| Server["mssqlcl --mcp<br/>(Self-contained .NET 10)"]
    Server -->|"Zero-config discovery"| IDE["VS Code / Antigravity IDE / Cursor<br/>(ms-mssql.mssql + SecretStorage)"]
    Server -->|"Fallback / Override"| Vault["Local OS Vault (~/.mssqlcl)<br/>DPAPI / secret-tool / Keychain"]
    Server -->|"Read-only guard<br/>&amp; T-SQL"| SQL[("SQL Server /<br/>Azure SQL")]
```

### 🎥 Quick Demo — End-to-End in Antigravity

<div align="center">
  <img src="assets/antigravity-demo.gif" alt="mssqlcl Antigravity Demo" width="820" />
</div>

---

## ✨ Features

| Capability | What it gives you |
| :--- | :--- |
| **Zero-Config IDE Discovery** | Automatically reads `mssql.connections` and `mssql.connectionGroups` (JSONC) from **Antigravity IDE**, **VS Code**, **Cursor**, and `~/.mssqlcl/connections.json`. |
| **Automatic Credential Resolution** | Supports **Windows Auth (`Integrated`)**, **SQL Login (`SqlLogin`)** via Electron `SecretStorage` (Windows DPAPI + AES-256-GCM, Linux `secret-tool` + `v10`/`v11`, macOS Keychain + `v10`) or local OS vault (`~/.mssqlcl`), and **Microsoft Entra ID / MFA (`AzureMFA`)**. |
| **20 Multi-Connection MCP Tools** | Full server discovery, connection management, schema/object inspection, Query Store diagnostics, and query execution keyed by `connectionId`. |
| **Token-Efficient Output** | Compact **CSV** output by default (optional `json`) with `--max-rows` capping (default `500`) to minimize LLM token usage. |
| **Read-Only Lexical Guard** | `--readonly` enabled by default: skips comments, string literals, and quoted identifiers while blocking DML/DDL/execution keywords (`INSERT`, `UPDATE`, `DELETE`, `MERGE`, `DROP`, `ALTER`, `CREATE`, `TRUNCATE`, `EXEC`, `SELECT ... INTO`, etc.). |
| **Clean `stdio` & Local Audit** | Diagnostics go exclusively to `stderr`. Queries are logged locally to JSONL at `~/.mssqlcl/audit.log` without touching target databases or logging secrets. |

---

## 📋 Prerequisites

- **Operating System:** **Windows** (`win-x64`), **Linux** (`linux-x64`), or **macOS** (`osx-arm64` / `osx-x64`).
- **Connection Source *(choose one)*:**
  - **Recommended (Zero-Config):** **VS Code**, **Antigravity IDE**, or **Cursor** with the **[SQL Server (`ms-mssql.mssql`)](https://marketplace.visualstudio.com/items?itemName=ms-mssql.mssql)** extension and your connections already saved.
  - **Standalone (No IDE required):** Manage profiles directly via `mssqlcl conn save` (stored under `~/.mssqlcl/` using Windows DPAPI, Linux `secret-tool`, or macOS Keychain) or `MSSQLCL_PWD_<PROFILE>` environment variables.
- **Runtime:**
  - **End users (Release ZIP / Installer):** **No .NET installation required** (self-contained binary).
  - **Building from source:** [.NET 10 SDK](https://dotnet.microsoft.com/download).

> [!TIP]
> If you already use the `ms-mssql.mssql` extension in VS Code or Antigravity IDE, you don't need to re-enter passwords or maintain separate connection strings—`mssqlcl` discovers them automatically.

---

## 📦 Installation

### Option 1: Windows Package Manager (`winget`) *(recommended for Windows)*

```powershell
winget install codevswia.mssqlcl
```

Installs `mssqlcl` from the official [Microsoft `winget-pkgs`](https://github.com/microsoft/winget-pkgs/tree/master/manifests/c/codevswia/mssqlcl) catalog with SHA-256 verification and automatic `PATH` setup (portable alias `mssqlcl`, no Administrator privileges required).

```powershell
# Keep up to date / inspect metadata (license, SHA-256, privacy policy) / remove
winget upgrade codevswia.mssqlcl
winget show codevswia.mssqlcl
winget uninstall codevswia.mssqlcl
```

### Option 2: One-Command Online Installer *(no .NET SDK required)*

#### 2.1 Windows (PowerShell)

```powershell
irm https://raw.githubusercontent.com/codevswia/mssqlcl/main/scripts/install.ps1 | iex
```

Downloads the latest release ZIP to `%LOCALAPPDATA%\Programs\mssqlcl` and adds it to your User `PATH` (no Administrator privileges required).

#### 2.2 Linux & macOS (`sh` / `curl`)

```bash
curl -fsSL https://raw.githubusercontent.com/codevswia/mssqlcl/main/scripts/install.sh | sh
```

Detects your OS/architecture (`linux-x64`, `osx-arm64`, `osx-x64`), verifies SHA-256 against `checksums.txt`, and installs to `~/.local/bin/mssqlcl` (removes macOS Gatekeeper quarantine automatically, no `sudo` required).

<details>
<summary><strong>Option 3: Portable Archive (Offline — Zero system changes)</strong></summary>

1. Download the archive for your platform from [GitHub Releases](https://github.com/codevswia/mssqlcl/releases):
   - Windows: `mssqlcl-vX.Y.Z-win-x64.zip`
   - Linux: `mssqlcl-vX.Y.Z-linux-x64.tar.gz`
   - macOS: `mssqlcl-vX.Y.Z-osx-arm64.tar.gz` or `mssqlcl-vX.Y.Z-osx-x64.tar.gz`
2. Extract it anywhere.
3. Choose how you want to run it:
   - **Portable (zero system changes):** Point your MCP config directly to the extracted `mssqlcl.exe` / `mssqlcl` binary.
   - **Install to User `PATH` (Windows):** Double-click `install.cmd` (or run `powershell -ExecutionPolicy Bypass -File .\install-local.ps1`).
   - **Install to `~/.local/bin` (Linux / macOS):** Run `sh ./install-local.sh`.
   - **Offline via main installer:** `.\scripts\install.ps1 -LocalZip path\to\archive.zip` or `sh ./scripts/install.sh --local path/to/archive.tar.gz`.

</details>

<details>
<summary><strong>Option 4: Build &amp; Install from Source (requires .NET 10 SDK)</strong></summary>

#### 4.1 Windows (PowerShell)

```powershell
# Build & run unit tests
dotnet test

# Build and install mssqlcl.exe to %LOCALAPPDATA%\Programs\mssqlcl and add to User PATH
.\scripts\install.ps1 -FromSource

# Or build a standalone self-contained binary from source
.\scripts\install.ps1 -FromSource -SelfContained
```

#### 4.2 Linux & macOS (`sh`)

```bash
# Build & run unit tests
dotnet test

# Build and install mssqlcl to ~/.local/bin
sh ./scripts/install.sh --from-source

# Or build a standalone self-contained binary from source
sh ./scripts/install.sh --from-source --self-contained
```

</details>

---

## 🔌 MCP Client Configuration

Different MCP clients use slightly different config file paths, JSON schemas, or CLI commands. Choose the configuration for your client:

### Antigravity IDE

- **Windows:** `%USERPROFILE%\.gemini\antigravity\mcp_config.json`
- **macOS / Linux:** `~/.gemini/antigravity/mcp_config.json`

```json
{
  "mcpServers": {
    "mssqlcl": {
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
```

### Cursor

- **Global (Windows):** `%USERPROFILE%\.cursor\mcp.json`
- **Global (macOS / Linux):** `~/.cursor/mcp.json`
- **Project:** `.cursor/mcp.json`

```json
{
  "mcpServers": {
    "mssqlcl": {
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
```

### Claude Desktop

- **Windows:** `%APPDATA%\Claude\claude_desktop_config.json`
- **macOS:** `~/Library/Application Support/Claude/claude_desktop_config.json`
- **Linux:** `~/.config/Claude/claude_desktop_config.json`

```json
{
  "mcpServers": {
    "mssqlcl": {
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
```

### VS Code

In current **VS Code (Copilot harness)**, the recommended configuration uses **`"mcpServers"`** with **`"type": "stdio"`**:

- **Global (Windows):** `%USERPROFILE%\.copilot\mcp-config.json` *(or `$COPILOT_HOME/mcp-config.json`)*
- **Global (macOS / Linux):** `~/.copilot/mcp-config.json` *(or `$COPILOT_HOME/mcp-config.json`)*
- **Workspace (shareable):** `.mcp.json` at the root of your repository

```json
{
  "mcpServers": {
    "mssqlcl": {
      "type": "stdio",
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
```

<details>
<summary>Legacy VS Code format (<code>.vscode/mcp.json</code> with <code>"servers"</code>)</summary>

Older VS Code local setups use `.vscode/mcp.json` with **`"servers"`** as the root key (deprecated in newer guided flows, kept for compatibility):

```json
{
  "servers": {
    "mssqlcl": {
      "type": "stdio",
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
```

</details>

### Claude Code

Use the CLI (recommended):

```bash
claude mcp add --transport stdio mssqlcl -- mssqlcl --mcp
```

Or add to `.mcp.json` (project) / `~/.claude.json` (user):

```json
{
  "mcpServers": {
    "mssqlcl": {
      "type": "stdio",
      "command": "mssqlcl",
      "args": ["--mcp"]
    }
  }
}
```

<details>
<summary><strong>Alternative: Run directly from NuGet via .NET 10 <code>dnx</code> (no PATH install required)</strong></summary>

If you have the .NET 10 SDK and prefer running `mssqlcl` directly from NuGet without installing the binary:

- **Antigravity IDE (`mcp_config.json`):**
  ```json
  {
    "mcpServers": {
      "mssqlcl": {
        "command": "dnx",
        "args": ["mssqlcl", "--", "--mcp"]
      }
    }
  }
  ```
- **Cursor (`mcp.json`):**
  ```json
  {
    "mcpServers": {
      "mssqlcl": {
        "command": "dnx",
        "args": ["mssqlcl", "--", "--mcp"]
      }
    }
  }
  ```
- **Claude Desktop (`claude_desktop_config.json`):**
  ```json
  {
    "mcpServers": {
      "mssqlcl": {
        "command": "dnx",
        "args": ["mssqlcl", "--", "--mcp"]
      }
    }
  }
  ```
- **VS Code (`.copilot/mcp-config.json` or `.mcp.json`):**
  ```json
  {
    "mcpServers": {
      "mssqlcl": {
        "type": "stdio",
        "command": "dnx",
        "args": ["mssqlcl", "--", "--mcp"]
      }
    }
  }
  ```
- **Claude Code (`.mcp.json` or `~/.claude.json`):**
  ```json
  {
    "mcpServers": {
      "mssqlcl": {
        "type": "stdio",
        "command": "dnx",
        "args": ["mssqlcl", "--", "--mcp"]
      }
    }
  }
  ```

</details>

> [!NOTE]
> If you installed `mssqlcl` in portable mode without adding it to `PATH`, replace `"mssqlcl"` in `"command"` with the full path (e.g. `"C:\\tools\\mssqlcl\\mssqlcl.exe"` on Windows, or `"/home/user/.local/bin/mssqlcl"` on Linux/macOS).

### Optional MCP Flags

| Flag | Default | Description |
| :--- | :--- | :--- |
| `--readonly` | enabled | Blocks DML/DDL/EXEC statements via lexical T-SQL inspection |
| `--readwrite` | off | Allows write/DDL statements in `mssql_run_query` |
| `--max-rows <N>` | `500` | Caps returned rows per result set |
| `--timeout <sec>` | `30` | Default SQL command timeout in seconds |
| `--source <mode>` | `auto` | `auto`, `antigravity`, `vscode`, `cursor`, or `local` |
| `--no-audit` | off | Disables writing to `~/.mssqlcl/audit.log` |

---

## 🎬 Video Walkthroughs

<details open>
<summary><strong>🚀 Antigravity (IDE + App) — Full Walkthroughs</strong></summary>

<blockquote>

<details>
<summary>▶️ <strong>Guide 1: SQL Login</strong> — Save connection, install <code>mssqlcl</code> MCP &amp; query SQL Server (3m 41s)</summary>

https://github.com/user-attachments/assets/b5a99cef-7ed1-4fe2-acab-0bd34b7e16ae

</details>

<details>
<summary>▶️ <strong>Guide 2: Microsoft Entra ID / MFA</strong> — Save Azure SQL MFA connection, install MCP &amp; query with AI (3m 38s)</summary>

https://github.com/user-attachments/assets/1ff4a37a-32d5-432e-9a07-061de0f1503d

</details>

</blockquote>

</details>

<details>
<summary><strong>💻 VS Code — Full Walkthroughs (Coming Soon)</strong></summary>

<blockquote>

*Walkthroughs for VS Code (`ms-mssql.mssql`) coming soon.*

</blockquote>

</details>

<details>
<summary><strong>⚡ Cursor — Full Walkthroughs (Coming Soon)</strong></summary>

<blockquote>

*Walkthroughs for Cursor (`ms-mssql.mssql`) coming soon.*

</blockquote>

</details>

<details>
<summary><strong>🤖 Claude Desktop — Full Walkthroughs (Coming Soon)</strong></summary>

<blockquote>

*Walkthroughs for Claude Desktop coming soon.*

</blockquote>

</details>

<details>
<summary><strong>⌨️ Claude Code — Full Walkthroughs (Coming Soon)</strong></summary>

<blockquote>

*Walkthroughs for Claude Code coming soon.*

</blockquote>

</details>

---

## 🛠️ MCP Tools Reference

`mssqlcl` exposes **20 database tools** to your AI assistant, supporting multiple simultaneous connections via `connectionId`:

| Category | Tool | Description |
| :--- | :--- | :--- |
| **Discovery** | `mssql_list_servers` | Lists discovered SQL Server profiles from Antigravity IDE, VS Code, Cursor, and local vault |
| **Connection** | `mssql_connect` | Opens a connection to a profile and returns a `connectionId` |
| **Connection** | `mssql_disconnect` | Closes an active `connectionId` session |
| **Connection** | `mssql_get_connection_details` | Returns active connection metadata (server, database, auth type, state) |
| **Connection** | `mssql_change_database` | Switches the active database context (`USE <db>`) for a `connectionId` |
| **Schema** | `mssql_list_databases` | Lists databases on the connected SQL Server instance |
| **Schema** | `mssql_list_schemas` | Lists schemas in the current database |
| **Schema** | `mssql_list_tables` | Lists tables (with schema and metadata) |
| **Schema** | `mssql_list_views` | Lists views in the current database |
| **Schema** | `mssql_list_functions` | Lists scalar/table-valued functions |
| **Query** | `mssql_run_query` | Executes T-SQL (protected by `--readonly` guard by default, CSV/JSON output) |
| **Query Store** | `mssql_query_store_status` | Checks Query Store state, storage usage, retention, and capture mode |
| **Query Store** | `mssql_query_store_top_queries` | Top N queries ranked by duration, CPU, logical reads, writes, memory, or executions |
| **Query Store** | `mssql_query_store_query_details` | SQL text, compile metadata, and aggregated runtime metrics for a `queryId` |
| **Query Store** | `mssql_query_store_history` | Time-bucketed execution history for a `queryId` |
| **Query Store** | `mssql_query_store_wait_stats` | Top Query Store wait categories (SQL Server 2017+ / Azure SQL) |
| **Query Store** | `mssql_query_store_plans` | Execution plans, metrics, forced status, and force failures for a `queryId` |
| **Query Store** | `mssql_query_store_analyze_query` | Consolidated diagnostic (details + plans + waits + multi-plan/failure flags) |
| **Query Store** | `mssql_query_store_verify_forced_plan` | Verifies whether a forced plan is active and free of force failures |
| **Query Store** | `mssql_query_store_force_plan` | Forces or unforces a plan (`--readwrite` required) |

---

## 💻 CLI Usage

Use the CLI directly to verify your environment, inspect discovered IDE profiles, or manage local OS-protected credentials (Windows DPAPI, Linux `secret-tool`, or macOS Keychain):

```powershell
# Verify environment, IDE discovery paths, and local vault health
mssqlcl doctor

# List discovered profiles and credential resolution status
mssqlcl conn list

# Test live connectivity for a profile (prefix with antigravity:, vscode:, or cursor: if duplicated)
mssqlcl conn test "MyServer\MyDatabase"
mssqlcl conn test "vscode:MyServer\MyDatabase"

# Create a local profile or store an OS-protected password override
mssqlcl conn save --profile "LocalDev" --server "localhost\SQLEXPRESS" --database "AppDb" --user "sa" --savepwd
mssqlcl conn save --profile "ExistingIdeProfile" --savepwd

# Delete a local profile
mssqlcl conn delete "LocalDev"
```

---

## 🔒 Security

> [!IMPORTANT]
> Only pass `--readwrite` against databases where write or DDL operations are explicitly intended.

- **Zero plaintext secret leaks:** `mssqlcl` never writes decrypted passwords to disk, `stdout`, `stderr`, or `audit.log`.
- **Safe IDE vault reading:** `state.vscdb` is copied to a temporary file in read-only mode before querying and deleted immediately afterwards, so it works safely even while **VS Code**, **Antigravity IDE**, or **Cursor** is running.
- **Zero target database footprint:** Audit logs are stored strictly locally at `~/.mssqlcl/audit.log`.
- **Privacy Policy:** Full details on data access, retention, user controls, and security are documented in [PRIVACY.md](PRIVACY.md).

---

## 👤 Author & Organization

- **Author:** Brayan Raul Sullca Ccarampa
- **Organization:** [codevswia](https://github.com/codevswia) — *Human Ideas. AI-Powered Development.*
- **Repository:** [github.com/codevswia/mssqlcl](https://github.com/codevswia/mssqlcl)
- **Listed on:** [WinGet](https://github.com/microsoft/winget-pkgs/tree/master/manifests/c/codevswia/mssqlcl) · [NuGet](https://www.nuget.org/packages/mssqlcl) · [Official MCP Registry](https://registry.modelcontextprotocol.io/?q=mssqlcl) · [Glama](https://glama.ai/mcp/servers/codevswia/mssqlcl)

## 📄 License

Distributed under the **MIT License** — see [LICENSE](LICENSE) for details.

<!-- mcp-name: io.github.codevswia/mssqlcl -->
