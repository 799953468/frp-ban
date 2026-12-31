# Security Policy / 安全策略

## Supported Versions / 支持范围

Security fixes are provided for the latest minor release series on the `v2.x` line (Protocol 2.0).

仅对最新 `v2.x` 正式版本提供安全修复。

## High-Sensitivity Areas / 重点安全边界

Please pay special attention to vulnerabilities in:

- **TLS & Authentication** (`TcpServerService`, `ClientConnectionService`, `CertificateTrust`, `HelloMessage`): token timing leaks, certificate validation bypass, frame-size DoS, or protocol downgrade.
- **HTTP Plugin & Web UI Access Control** (`PluginEndpoints`, `ManagementEndpoints`, `ClientUiEndpoints`, `IpNetworkList`, `IpRateLimiter`): `Token` vs `WebUi.Token` isolation, CIDR allowlist bypass, CSP/XSS, brute-force rate limiting, or header/log injection.
- **Rule Parsing & Matching** (`RulesLoader`, `CompiledRule`, `RuleMatchEngine`, `RuleTestService`): YAML deserialization safety, ReDoS regex timeouts, or dry-run isolation breaches.
- **Persistence & Filesystem Permissions** (`BanService` WAL/snapshot, `ClientBanTracker`, systemd `ProtectSystem=strict` / `ReadWritePaths`): symlink/path traversal or corrupt-input crashes.
- **CI / Release Supply Chain** (`.github/workflows/`): untrusted fork PR execution (`pull_request_target`) or release checksum tampering.

## Reporting a Vulnerability / 报告安全漏洞

**Please do NOT open a public GitHub Issue for security vulnerabilities.**

**请勿通过公开 Issue 披露安全漏洞。**

1. Report privately via GitHub Security Advisories:
   **https://github.com/799953468/frp-ban/security/advisories/new**
2. Include affected `frp-ban` version, reproduction steps or PoC, potential impact, and any suggested mitigation.
3. Initial acknowledgment is targeted within 72 hours; once verified, a fix will be prepared and coordinated before public disclosure.
