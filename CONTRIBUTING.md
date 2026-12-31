# Contributing to frp-ban / 贡献指南

感谢关注并参与 **frp-ban** 开发！以下指南帮助你快速完成本地构建、测试与 Pull Request 提交。

Thanks for contributing to **frp-ban**! This guide summarizes local setup, testing, and PR conventions.

---

## 开发环境 / Development Setup

| 组件 | 要求 |
|---|---|
| .NET SDK | .NET 11.0 (`FrpBan.slnx`) |
| 前端工具链（仅修改 `web/` 时） | Node.js 22+ & `pnpm` 12+ |
| Python（仅修改打包或机器人脚本时） | Python 3.12+（仅使用标准库，无额外依赖） |

```bash
git clone https://github.com/799953468/frp-ban.git
cd frp-ban
dotnet test FrpBan.slnx -c Release
```

如修改了前端代码（`web/`）：

```bash
cd web
pnpm install --frozen-lockfile
pnpm build
```

> `pnpm build` 会把编译后的生产包直接输出到 `src/FrpBan/WebUi/` 与 `src/FrpBan.Client/WebUi/`，CI 会校验嵌入式产物与 `web/` 源码保持零漂移。

---

## 代码分层约定 / Architecture Overview

- `src/FrpBan.Protocol/` — TLS 二进制协议（Protocol 2.0）、帧编解码、能力协商、IP 网段/限流、证书校验与静态资源预压缩工具。
- `src/FrpBan/` — 服务端：`frps` HTTP 插件、TLS 监听服务、`BanService`（NDJSON WAL + 快照压缩）、在线节点追踪与 `/admin/` Web UI 托管。
- `src/FrpBan.Client/` — 客户端：共享日志源监听（文件与 systemd journal）、YAML 规则解析与正则/JSON 匹配、零停机规则热重载、本地封禁持久化与服务端同步、可选客户端 Web UI。
- `web/` — `pnpm` monorepo（`packages/shared`、`client`、`server`），基于 Vite + React 19 + HeroUI v3 + Tailwind CSS v4。
- `packaging/` & `scripts/release.py` — 多平台自包含打包（`deb`/`rpm`/`pkg.tar.zst`/`apk`/`tar.gz`/`zip`）与发布校验脚本。
- `.github/scripts/` — Issue/PR 自动化机器人与标签同步脚本。

---

## 提交前检查 / Pre-PR Checks

1. **.NET 单元测试与集成测试**：
   ```bash
   dotnet test FrpBan.slnx -c Release --verbosity minimal
   ```
2. **如修改了 `web/` 前端**：
   ```bash
   cd web && pnpm install --frozen-lockfile && pnpm build
   git diff --exit-code -- src/FrpBan/WebUi src/FrpBan.Client/WebUi
   ```
3. **如修改了打包或 `.github/` 机器人脚本**：
   ```bash
   PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s scripts/tests -v
   PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s .github/scripts -p "test_*.py" -v
   ```
4. **安全底线**：
   - 严禁将真实 `Token`、`WebUi.Token`、私钥或证书提交进仓库。
   - 协议层改动须保持 Protocol 2.0 向后兼容并通过 `ProtocolJsonCompatibilityTests`。

---

## PR 标题与自动化机器人 / PR Conventions & Bot

- **PR 标题需符合 Conventional Commits**（由 `PR Title Check` 自动校验；Draft 阶段仅警告，转为 Ready 后强校验）：
  - 格式：`type(scope): concise summary`
  - 常用 `type`：`feat` / `fix` / `docs` / `refactor` / `perf` / `test` / `style` / `build` / `ci` / `chore` / `revert`
  - 常用 `scope`：`server` / `client` / `protocol` / `webui` / `rules` / `packaging` / `ci` / `docs`
  - 示例：`feat(client): persist tracked bans across restarts`、`fix(webui): resolve shared Tailwind source path`
- **关联 Issue**：在 PR 正文使用 `Closes #N` 或 `Fixes #N` 以便合并时自动关闭对应 Issue。
- **CI 状态回写**：PR 触发 `CI` 运行完成后，机器人会自动将测试结果与 `self-contained-linux-x64` 构建产物链接更新到 PR 摘要评论。

---

## 许可协议 / License

提交至本仓库的代码与文档将遵循本项目的 **[MIT](LICENSE)** 许可协议。
