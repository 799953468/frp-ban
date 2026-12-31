> 提交前请阅读 [贡献指南 / Contributing Guide](CONTRIBUTING.md)。

## 变更摘要 / Summary

<!-- 请简明说明本次 PR 解决了什么问题或新增了什么能力 / Briefly explain what this PR changes and why. -->

## 关联 Issue / Linked Issue

<!-- 例如: Fixes #123 或 Refs #123 / e.g. Fixes #123 or Refs #123 -->

## 变更类型 / Change Type

- [ ] `fix` — 问题修复 / Bug fix
- [ ] `feat` — 新功能 / New feature
- [ ] `security` — 安全加固或漏洞修复 / Security
- [ ] `refactor` / `perf` — 重构或性能优化 / Refactor or performance
- [ ] `docs` / `ci` / `chore` — 文档、CI 或工程维护 / Docs, CI, or maintenance

## 测试与验证 / Testing & Verification

- [ ] `dotnet test FrpBan.slnx -c Release`
- [ ] `cd web && pnpm install --frozen-lockfile && pnpm build`（如修改了 `web/`）
- [ ] `python3 -m unittest discover -s scripts/tests -v`（如修改了打包或发布脚本）
- [ ] 实机验证 / Runtime verification（如适用，注明 OS / `frps` 版本 / 服务端或客户端场景）：
  - Environment:

## 提交清单 / Checklist

- [ ] PR 标题符合 Conventional Commits 规范（例如 `feat(client): ...` / `fix(server): ...` / `fix(webui): ...`）
- [ ] 若修改了 `web/`，已重新编译并提交同步的 `src/FrpBan/WebUi/` 与 `src/FrpBan.Client/WebUi/` 嵌入式产物
- [ ] 未将个人敏感信息、私钥、证书或真实 `Token` 写入代码、测试或示例配置
- [ ] 若修改了 Protocol 2.0 报文、配置项或用户可见行为，已保持向后兼容（或明确说明升级影响）并补充单测
