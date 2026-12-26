# 本地构建和验证

在 Windows 安装 .NET 8 SDK，从仓库根目录运行以下命令。

```powershell
dotnet build Tianji.csproj -c Release --artifacts-path tmp/build
dotnet build tests/CommunityRegression/CommunityRegression.csproj -c Release --artifacts-path tmp/build
dotnet tmp/build/bin/CommunityRegression/release/CommunityRegression.dll
```

启动 tmp/build/bin/Tianji/release/Tianji.exe，保留输出目录中的依赖文件。

本地检查覆盖启动器、窗口、配置和离线战报。完整游戏登录与线上对战未验收。回放测试仅使用有权处理的本地资料和录像，勿提交真实账号及录像。

## 选择工程

完整客户端使用 [Tianji.csproj](../Tianji.csproj)。Tianji.Core.csproj 仅用于早期的部分核心验证。各项目统一使用上面的输出参数，避免共享中间目录。可选回放检查见[验证指南](TESTING.md)。

## 以往本地记录

| 范围 | 已记录结果 |
| --- | --- |
| 社区版构建与检查 | 构建 0 错误、2 个事件警告，72 项检查通过 |
| 合成样本 | 普通和压缩录像各一份，8 次结算及重复输入检查通过 |
| 更早的真实样本 | 100 份、5895 帧、2015 次结算，基础状态摘要一致，另有 25 项界面和边界检查 |

各批记录独立。上述数字不代表每次文档更新都重新执行过，也不证明所有宠物机制均已验证。
