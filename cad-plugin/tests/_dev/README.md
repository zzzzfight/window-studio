# 在 Linux / macOS 上开发内核层

这个目录只解决一件事：**不装 Windows、不装 AutoCAD，也能改 `src/Core/` 并跑测试**。

四个 `*.Dev.csproj` 和 `build.cmd` 里那条 `csc /target:exe tests\XxxTests.cs src\Core\*.cs` 是等价的，
区别只是编译器和运行时：Windows 上是 net48 + csc（和 AutoCAD 宿主一致），这里是 net8 + `dotnet`。

## 跑

```bash
# 需要 .NET 8 SDK
dotnet --version

cd cad-plugin/tests/_dev
./run-all.sh               # 四个套件全跑，退出码 0 = 全过
./run-all.sh /tmp/reports  # 报告写到这里，默认写 ./out/
```

单独跑一个：

```bash
dotnet run --project ProfileSimplifyTests.Dev.csproj -c Release -- /tmp/reports
```

`bin/`、`obj/`、`out/` 都已被 `.gitignore` 覆盖，不会污染仓库。

## 边界（很重要，别指望这里能代替 Windows）

| 能做 | 不能做 |
| --- | --- |
| 改 `src/Core/**` 并用四个套件验证 | 编 `src/Cad/**`（依赖 `acmgd.dll` / `acdbmgd.dll` / `accoremgd.dll`，只有 AutoCAD 安装目录里才有，且是 Windows x64） |
| 跑 `CriticalSection` 类的纯算法（简化、切割、分类、JSON） | 跑 `build.cmd`、打包 `WindowStudio.dll`、`NETLOAD` 冒烟 |
| 用 net8 提前发现"新语法/新 API"问题 | 证明在 net48 + AutoCAD 宿主里行为一致 |

所以典型分工是：**Linux 上写算法、跑测试、审 PR；Windows 上打包、在 AutoCAD 里点一遍**。

## 两个已知的跨平台差异

1. **`double.ToString("R")`**：`src/Core/Json.cs` 和 `MemberModel.cs` 用它写浮点数。
   .NET Framework 的 `"R"` 和 .NET Core 3.0+ 的"最短往返"表示在个别数值上**输出的字符串不同**。
   影响：Linux 上生成的 `.wsasset.json` / `.member.json` 字节可能和 Windows 生成的不完全一样。
   **不要拿 Linux 的产物当 Windows 侧的 golden 文件**；测试本身是"写完再读回来比对数值"，不受影响。
2. **换行**：报告文件用 `AppendLine`，Linux 上是 LF，Windows 上是 CRLF。
   测试只比较内容、不比较报告字节，所以没事；但别把 `*-report.txt` 提交进仓库。
