# Privacy Policy

**Product:** `mssqlcl` (`codevswia.mssqlcl`)  
**Repository:** [https://github.com/codevswia/mssqlcl](https://github.com/codevswia/mssqlcl)  
**Last updated:** 2026-12-31

`mssqlcl` is a local SQL Server Model Context Protocol (MCP) server and command-line tool published by `codevswia`. It runs entirely on the user's machine and communicates with MCP clients over standard input/output (`stdio`).

This Privacy Policy explains what data `mssqlcl` accesses, stores, transmits, and protects in accordance with the [Windows Package Manager Repository Policies (Section 1.5.1)](https://learn.microsoft.com/windows/package-manager/package/windows-package-manager-policies#151).

---

## 1. Data Accessed and Persisted

`mssqlcl` does **not** create user accounts and does **not** collect telemetry, analytics, usage statistics, crash reports, or advertising identifiers.

All data accessed or persisted remains on the local machine unless the user explicitly connects to a remote SQL Server / Azure SQL instance or uses an MCP/AI client that processes tool responses.

### 1.1 Saved Connection Metadata (Read & Locally Persisted)
- **IDE discovery (read-only):** Reads saved `mssql.connections` and `mssql.connectionGroups` settings (JSONC) from local configuration directories for:
  - Antigravity IDE (`Antigravity IDE` under the OS config directory)
  - Visual Studio Code (`Code` under the OS config directory)
  - Cursor (`Cursor` under the OS config directory)
- **Local profiles (read/write):** When you save profiles with `mssqlcl conn save`, connection metadata (profile name, ID, server, database, authentication type, username, connection options) is stored in `~/.mssqlcl/connections.json`. Passwords are stripped before writing `connections.json`.

### 1.2 SQL Credentials (Read & OS-Protected Local Storage)
- **IDE SecretStorage (read-only):** For `SqlLogin` profiles configured in supported IDEs, `mssqlcl` reads encrypted credentials from Electron `SecretStorage` (`state.vscdb` and `Local State`) using OS-level protection (Windows DPAPI + AES-256-GCM, Linux `secret-tool` / Secret Service, or macOS Keychain).
- **Local OS-protected vault (read/write):** Passwords saved via `mssqlcl conn save` are stored using:
  - **Windows:** DPAPI (`DataProtectionScope.CurrentUser`) in `~/.mssqlcl/vault.json`
  - **Linux:** Secret Service (`secret-tool`, service name `mssqlcl`)
  - **macOS:** Keychain (`security`, service name `mssqlcl`)
- **Environment variables (read-only):** Optionally reads `MSSQLCL_PWD_<SANITIZED_PROFILE_NAME>` when configured by the user.
- **Windows Authentication & Entra ID MFA:** Handled directly by `Microsoft.Data.SqlClient` / OS authentication or interactive Microsoft Entra ID authentication when `Integrated` or `AzureMFA` is selected.

### 1.3 Query Results and Audit Logs
- **Query data (transient, not persisted by `mssqlcl`):** SQL statements, schema metadata, Query Store diagnostics, and query results are processed in memory and returned directly to your terminal or MCP client (capped by `--max-rows`, default `500`). `mssqlcl` does not store query result sets on disk.
- **Local audit log (persisted when enabled):** By default, `mssqlcl` appends structured JSON Lines (JSONL) events to `~/.mssqlcl/audit.log` containing:
  - UTC timestamp (`ts`)
  - Action (`action`) and status (`status`)
  - Connection ID (`connectionId`), profile name (`profile`), server (`server`), database (`database`)
  - Action detail (`detail`, such as query/operation summary or error info)
  
  **Secrets and passwords are never written to `audit.log`, `stdout`, or `stderr`.**

---

## 2. Data Transmission and Recipients

`mssqlcl` does **not** transmit any data to `codevswia` or to any telemetry, analytics, or advertising service.

Data leaves the `mssqlcl` process only to destinations explicitly configured by the user:
1. **Target SQL Server / Azure SQL instances:** Connection credentials and SQL statements are sent directly to the database server configured in your connection profile using `Microsoft.Data.SqlClient`.
2. **Microsoft Entra ID (if `AzureMFA` is used):** Standard authentication flows managed by `Microsoft.Data.SqlClient` / Microsoft Identity libraries.
3. **Your MCP / AI client (over local `stdio`):** Tool outputs (connection summaries, schema metadata, Query Store diagnostics, and query results) are returned to the MCP client you chose to run (for example, Antigravity IDE, VS Code, Cursor, or Claude Desktop). How that client further transmits, stores, or processes those outputs is governed by that client's and model provider's own privacy policy.

---

## 3. Purposes of Processing

`mssqlcl` accesses and processes data solely to provide its core functionality requested by the user:
- Discovering and managing user-configured SQL Server / Azure SQL connection profiles.
- Authenticating to the user's target databases without requiring duplicate plaintext passwords.
- Executing T-SQL queries, inspecting database schemas, and reading Query Store diagnostics.
- Maintaining a local, non-secret audit trail of operations performed via MCP mode.

---

## 4. Retention and Deletion

`mssqlcl` stores local state only in `~/.mssqlcl/` (and, on Linux/macOS, the OS keyring under service name `mssqlcl`). There is no remote server storing your data for `codevswia`, and local files remain until you delete them.

To delete your local data:
- **Delete a saved profile and its secret:** Run `mssqlcl conn delete <id-or-name>`.
- **Delete the audit log:** Delete `~/.mssqlcl/audit.log`.
- **Delete all local metadata and Windows DPAPI vault entries:** Delete the `~/.mssqlcl/` directory (`%USERPROFILE%\.mssqlcl` on Windows).
- **Remove Linux/macOS keyring entries:** Remove entries stored under service `mssqlcl` via `secret-tool` (Linux) or Keychain Access / `security` (macOS).
- **IDE connections:** `mssqlcl` never modifies or deletes your IDE configuration files; manage those directly inside VS Code, Antigravity IDE, or Cursor.

---

## 5. User Controls

Users control what `mssqlcl` can access, execute, and record:
- **Read-only guard by default (`--readonly`):** MCP mode blocks DML, DDL, and execution statements unless you explicitly pass `--readwrite`.
- **Disable local audit logging (`--no-audit`):** Prevents `mssqlcl` from writing to `~/.mssqlcl/audit.log`.
- **Limit discovery sources (`--source`):** Restrict profile discovery to `auto`, `antigravity`, `vscode`, `cursor`, or `local`.
- **Cap returned data (`--max-rows` / `--timeout`):** Limit rows returned to MCP clients (default `500`) and query execution timeout (default `30` seconds).
- **Explicit credential management:** Save, override, or remove local profiles and secrets at any time via `mssqlcl conn` commands or environment variables.

---

## 6. Security Safeguards

- **In-memory credential handling:** Resolved passwords are kept in memory only for establishing SQL connections and are never written to `stdout`, `stderr`, `connections.json`, or `audit.log`.
- **Encryption at rest:** Local vault secrets rely on OS-provided protection (Windows DPAPI scoped to `CurrentUser`, Linux Secret Service, or macOS Keychain). IDE `SecretStorage` credentials are decrypted only in memory as needed.
- **Read-only protection:** Enabled by default with lexical T-SQL inspection (`SqlReadOnlyGuard`) to prevent unintended writes.
- **Clean transport:** MCP communication uses local `stdio` JSON-RPC; diagnostics go exclusively to `stderr`.
- **Release integrity:** Official releases publish SHA-256 checksums (`checksums.txt`) verified by the installers.

For reporting security vulnerabilities, please see [SECURITY.md](SECURITY.md).

---

## 7. Changes and Contact

Updates to this policy will be published at this URL (`https://github.com/codevswia/mssqlcl/blob/main/PRIVACY.md`) with an updated revision date.

For privacy questions or requests, please open an issue at:
- **Support / Privacy Inquiries:** [https://github.com/codevswia/mssqlcl/issues](https://github.com/codevswia/mssqlcl/issues)
- **Security Reports:** [https://github.com/codevswia/mssqlcl/security/advisories/new](https://github.com/codevswia/mssqlcl/security/advisories/new)
