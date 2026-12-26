# 计数与血脉标记

[开发指南](DEVELOPMENT.md) · [验证指南](TESTING.md)

## 跟踪一次结算

以怒火为例，在 [CombatRound.cs](../Tianji/Core/Combat/CombatRound.cs) 搜索 `YakRage.ObserveRound`，再打开 [YakRageMechanics.cs](../Tianji/Core/Combat/YakRageMechanics.cs) 核对触发条件。这里只说明查找方法，各宠物的消费顺序以对应机制证据为准。

1. 先记录局次、回合、双方、槽位、主动或被动来源和结算前状态。
2. 对比 [BattleReplay.Feed](../Tianji/Core/Combat/BattleReplay.cs) 输入前后的状态。检查同一结算是否重复进入，区分追加效果与新动作。
3. 如果状态正确而摘要缺失，沿 [播报窗口](../Tianji/UI/BroadcastForm.cs) 和 [浮窗](../Tianji/UI/FloatingWatcher.cs) 检查筛选与布局。不要为了补显示再加一次计数。

## 新增规则的最小案例

| 场景 | 断言 |
| --- | --- |
| 首次与重复施加 | 明确叠加、刷新或忽略，分别验证层数和到期回合 |
| 满层消费后再次触发 | 旧值只消费一次，下次合法触发能重新累计 |
| 切换、阵亡、复活 | 分开验证离场清除、逐宠保留和队伍效果 |
| 镜像与同名宠物 | 按实际持有者区分，镜像后数值跟随对应槽位 |
| 未知 PP、随机目标 | 不补零，不猜目标，不把候选值当成确认读数 |
| 战斗结束与新局 | 检查终局展示和新局初值，避免上局状态串入 |

提交时附机制出处及最小合成输入。每个案例写明输入前状态、触发事件、期望状态和展示位置。基础状态摘要未覆盖全部标记，需逐项断言。
