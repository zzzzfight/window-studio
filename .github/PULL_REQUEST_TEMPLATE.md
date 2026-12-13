## 这个 PR 做了什么

<!-- 一句话说清动机；如果是修 bug，写清复现步骤和根因 -->

## 影响面

- [ ] `cad-plugin/src/Core`（纯 C# 内核，零 AutoCAD 引用）
- [ ] `cad-plugin/src/Cad`（AutoCAD 适配层）
- [ ] Web 端（`src/`、`scripts/`）
- [ ] 资产格式 / JSON 结构（`*.wsasset.json`、`*.member.json`）
- [ ] 仅文档

## 怎么验证的

- [ ] `CoreTests` / `ContourTests` / `MemberTests` / `ProfileSimplifyTests` 四个套件全绿
- [ ] `csc /target:library src\Core\*.cs` 通过（内核没被 AutoCAD 污染）
- [ ] 在 AutoCAD 里实机跑过（如果是 `src/Cad` 的改动，附命令与结果）
- [ ] Web 端 `pnpm build && pnpm test`

命令与关键输出贴在这里：

```text
（粘贴）
```

## 截图 / 截图说明

<!-- 涉及 UI、几何、简化效果时必须给；前后对比最有用 -->
