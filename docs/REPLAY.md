# 离线回放

[使用指南](GITHUB_PREVIEW.md) · [验证指南](TESTING.md)

在「回放助手」中选择「打开录像」，打开兼容的本地 JSONL。需要反向查看时先勾选「镜像」。界面提供本地战报，不播放游戏内动画。仓库不附真实录像和游戏数据库。

## 从文件到战报

1. [GameForm.Replay.cs](../Tianji/UI/GameForm.Replay.cs) 的 `PlayLocalReportAsync` 调用 [ReplayPlan](../Tianji/Core/Replay/ReplayPlan.cs) 加载录像。多局文件排查时记下选中的局次。
2. 镜像分支执行 `ReplayMirror.Apply`，随后进行视图映射。用 `ForBroadcast` 选出本局用于播报的步骤。
3. `PlayReplayBroadcastAsync` 将步骤交给 [BattleReplay.Feed](../Tianji/Core/Combat/BattleReplay.cs)。核对 [CombatRound](../Tianji/Core/Combat/CombatRound.cs) 的结算结果，再看 [BroadcastForm](../Tianji/UI/BroadcastForm.cs) 的显示。

## 反馈时怎么描述

记录版本、局次、回合、视角、槽位和前后读数。注明直接打开、镜像打开、停止再开是否有差别。用虚构标识替换账号和昵称。请勿附真实录像、完整日志或原始数据。

[ReplaySmoke](../tests/ReplaySmoke/Program.cs) 可以读取压缩样本。该能力仅说明测试工具的输入范围，界面请优先使用普通 JSONL。
