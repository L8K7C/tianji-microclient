# 本地验证

[构建与基础检查](BUILD_STATUS.md) · [回放流程](REPLAY.md) · [机制检查表](MECHANICS.md)

先按构建页运行 [CommunityRegression](../tests/CommunityRegression/Program.cs)。这是控制台检查程序，构建成功后还要执行 DLL。确认退出码为 0，并检查输出中的失败项。

## 可选的回放检查

在 Windows PowerShell 中从仓库根目录执行。把两个变量改为自己有权使用的本地数据表目录和录像目录。两者均不随仓库分发。

```powershell
$data = 'D:\local-only\data'
$replays = 'D:\local-only\replays'
dotnet build tests/ReplaySmoke/ReplaySmoke.csproj -c Release --artifacts-path tmp/build
if ($LASTEXITCODE -ne 0) { throw 'ReplaySmoke build failed' }
dotnet tmp/build/bin/ReplaySmoke/release/ReplaySmoke.dll $data $replays
$LASTEXITCODE
```

[采样代码](../tests/ReplaySmoke/Program.cs)递归选取最多 60 个小于 2,000,000 字节的普通 JSONL 和 40 个 JSONL.GZ 文件。追加 `--quick` 只取前 3 个。默认同时检查引擎和观察器，`--engine-only` 会跳过观察器。

| 输出 | 如何判断 |
| --- | --- |
| `starts`、`settlementChecks`、`failures` | 至少一次开局和结算，失败数为零，进程退出码为 0 |
| `duplicateChecks`、`watcherChecks` | 核实重复输入与观察器检查确实执行 |
| `stateDigest` | 在相同数据表、样本和读取顺序下比较回合、终局、出战槽、精力、护盾、强化与已知 PP 等基础状态 |

摘要相同仍需单独检查血脉层数、持续时间与播报。比较两个版本时使用相同的小型合成样本集，记录版本、样本顺序、输出及首次分歧回合。不要为消除差异直接覆盖旧预期。

## 界面复查

默认打开启动器，进入主窗口后关闭。再以 `--preview` 启动，检查工具栏和面板切换。涉及回放时补测镜像、停止、再次打开和下一局初值。没有合法样本时注明跳过范围。
