# 二次开发指南

[首页](../README.md) · [本地构建](BUILD_STATUS.md) · [贡献约定](../CONTRIBUTING.md)

第一次读代码，建议先运行主窗口预览，再打开一份有权使用的本地录像。从界面向下追一个数字，比从整个工程开始读更容易定位。

| 想做什么 | 从哪里开始 | 检查什么 |
| --- | --- | --- |
| 调整启动行为 | [Program.cs](../Community/Program.cs) | 默认启动与 `--preview` 分支都能关闭 |
| 调整主窗口与浮窗 | [ChromeSurface](../Tianji/UI/ChromeSurface.cs)、[FloatingWatcher](../Tianji/UI/FloatingWatcher.cs) | 双方视角、小窗口及缩放后文字不遮挡 |
| 排查回放与播报 | [GameForm.Replay](../Tianji/UI/GameForm.Replay.cs)、[BroadcastForm](../Tianji/UI/BroadcastForm.cs) | 选局、镜像、停止、重新打开 |
| 核对计数与血脉 | [BattleReplay](../Tianji/Core/Combat/BattleReplay.cs)、[CombatRound](../Tianji/Core/Combat/CombatRound.cs) | 对照结算前后同一方、同一槽位的状态 |
| 调整标记图形 | [MarkIcons](../Tianji/Core/Combat/MarkIcons.cs) | 图形变化不影响规则、层数与持续时间 |

## 第一次修改

1. 按[构建说明](BUILD_STATUS.md)先跑一次未修改版本，记下输出和已有警告。
2. 选择单个场景。比如某层数在换回场上后消失，先用[机制检查表](MECHANICS.md)判断是快照缺值还是界面漏画。
3. 在对应模块修改。现有控件只读状态，避免在重绘或悬停时推进结算。
4. 新增主工程源码时，在 [Tianji.csproj](../Tianji.csproj) 的同类条目附近显式列出文件。工程关闭了默认项目收集。测试工程按各自项目文件处理。
5. [文件白名单](../.gitignore)默认忽略新文件。只为审核过的文件添加精确路径。不要放开整个目录或强制加入被忽略的文件。

例如新增本地规则文件，工程与白名单分别需要下列条目。示例路径不代表已有文件。

```xml
<Compile Include="Tianji/Core/Combat/ExampleMechanics.cs" />
```

```gitignore
!/Tianji/Core/Combat/ExampleMechanics.cs
```

## 提交前

按[验证指南](TESTING.md)复查原场景及相邻场景。运行以下只读检查，确认文件没有遗漏或夹带本地数据。未跟踪文件需要单独打开审阅。

```powershell
git status --short --untracked-files=all
git diff --check
git diff --cached --check
git diff --cached --stat
```

改动说明写明复现条件、修改原因、验证范围与未验证内容。涉及第三方代码或图片时附来源及授权范围。对外提供修改版时请遵守[许可协议](../LICENSE)第四条。
