<div align="center">
<h1>天机微端</h1>
<p><strong>tianji-microclient · C# 社区版</strong></p>
<p>保留原版界面，让计数、血脉标记与回放逻辑清楚可查。</p>
<p><strong>简体中文</strong> &nbsp;|&nbsp; <a href="README.en.md">English</a></p>
<p><code>Windows</code> &nbsp; <code>.NET 8</code> &nbsp; <code>WinForms</code> &nbsp; <code>源码可用 · 非商业许可 1.0</code></p>
<p><a href="#快速开始">快速开始</a> · <a href="#二次开发">二次开发</a> · <a href="CHANGELOG.md">更新记录</a> · <a href="#学习交流">学习交流</a> · <a href="SUPPORT.md">支持作者</a></p>
</div>

---

> **使用范围**　社区版未提供游戏登录、私有服务、游戏资源和数据库。

<div align="center">
<img src="https://github.com/user-attachments/assets/b8015399-5c1c-4fc2-9d64-a181446d9eff" width="860" alt="原版启动器 · 未附带雪景资源时使用原版星图背景">
<p><sub>原版启动器 · 未附带雪景资源时使用原版星图背景</sub></p>
</div>

<details>
<summary>展开查看完整主窗口</summary>

<img src="https://github.com/user-attachments/assets/07b5b9d1-eabc-463d-82db-29b178399136" width="860" alt="原版主窗口的无连接预览">

游戏区为占位，头像和图片缺失时使用原版兜底显示。界面预览不代表在线游戏已接通。

</details>

## 快速开始

在 Windows 安装 **.NET 8 SDK**，从仓库根目录运行以下命令。恢复 NuGet 依赖需要可用的包源或本地缓存。

```powershell
dotnet build Tianji.csproj -c Release --artifacts-path tmp/build
.\tmp\build\bin\Tianji\release\Tianji.exe
```

保留整个输出目录。启动命令末尾加 `--preview` 可直接预览主窗口，加 `--capture` 可生成本地截图。配置保存在程序旁的 `community-data/`。

第一次看战报，进入 **回放助手 → 打开录像**，选择兼容的本地 JSONL 文件。要切换双方视角，先勾选「镜像」。录像与数据表需自行准备并确保有权使用。

## 功能范围

| 模块 | 可以查看的内容 |
| --- | --- |
| 原版界面 | 启动器、工具栏、主窗口与各助手面板 |
| 战斗状态 | 天机计数、血脉标记、战斗摘要与本阵点兵，覆盖双方和场下宠物 |
| 离线战报 | 录像解析、逐回合结算、快照更新与镜像播报，不提供游戏内动画回放 |
| 辅助面板 | 对战、宠物、改模和娱乐助手。改模规则仅在本地编辑，段位仅缓存本人记录 |

已移除游戏登录、票据续签、私有服务、会员功能、对手缓存、自动补查、备用网络捕获、资源替换、证书安装及 hosts 代理。仓库仍含部分在线 Hook、数据改写和自动化源码。面板可见不代表在线功能可用或已获授权。

## 二次开发

```mermaid
flowchart LR
    A[本地录像] --> B[ReplayPlan] --> C[BattleReplay]
    C --> D[回合结算] --> E[状态快照]
    E --> F[计数与标记]
    E --> G[战斗播报]
    style D fill:#282322,stroke:#d8ad62,color:#fff1cf
```

看启动流程从 [Program.cs](Community/Program.cs) 开始，查宠物机制从 [CombatRound.cs](Tianji/Core/Combat/CombatRound.cs) 开始。完整界面使用 [Tianji.csproj](Tianji.csproj)。新增主工程文件时，记得同时登记到工程和[文件白名单](.gitignore)。

| 想做什么 | 推荐阅读 |
| --- | --- |
| 编译并找到代码入口 | [构建说明](docs/BUILD_STATUS.md) · [开发指南](docs/DEVELOPMENT.md) · [常见问题](docs/FAQ.md) |
| 跟踪一个回合的读数 | [计数与血脉](docs/MECHANICS.md) · [离线回放](docs/REPLAY.md) · [回归验证](docs/TESTING.md) |
| 准备一项改动 | [贡献约定](CONTRIBUTING.md) · [维护方向](docs/ROADMAP.md) · [变更记录](CHANGELOG.md) |
| 确认使用边界 | [资源范围](docs/EXCLUDED_MODULES.md) · [使用指南](docs/GITHUB_PREVIEW.md) · [安全反馈](SECURITY.md) |

请勿提交凭据、真实录像、日志、游戏素材、数据库或编译产物。

## 源码许可 · 1.0

本协议允许非商业二次开发，要求保留原作者署名和原仓库地址，对外提供修改版时公开完整对应源码。商用需另行书面授权，禁止冒充原作者或官方。

**自 2026 年 12 月 27 日起生效。** 附商用限制的自定义源码可用许可不标为 MIT、GPL 或 OSI 标准开源许可。第三方及贡献者的独立权利不因本许可自动转移。

[中文许可全文](LICENSE)

## 学习交流

欢迎来 **天机微端（内部群）** 一起讨论 C# 开发、宠物机制和回放分析。

用 QQ 扫码，或搜索群号 **1125266802**。

<img src="https://github.com/user-attachments/assets/18c08dff-714e-41ec-a36f-a13335f90baf" width="260" alt="天机微端 QQ 群二维码">

[查看原图](docs/community/qq.png)

## 支持作者

如果项目对你有帮助，可以自愿支持维护。赞助与正式许可下的使用和二开无关。支持款不购买功能、服务、商用授权或官方背书。

<details>
<summary>支付宝自愿支持 · 点击展开</summary>

<img src="https://github.com/user-attachments/assets/0c08b32f-4279-412c-9bd9-54d229fcf0c3" width="240" alt="维护者提供的支付宝自愿支持收款码">

[查看收款码原图](https://github.com/user-attachments/assets/0c08b32f-4279-412c-9bd9-54d229fcf0c3)

请在支付宝中自行核对实际收款对象。原图未修改，也未识别或另行列出收款账号。

</details>

[支持说明](SUPPORT.md)

## 文档入口

[构建记录](docs/BUILD_STATUS.md) · [第三方依赖](THIRD_PARTY_NOTICES.md) · [贡献说明](CONTRIBUTING.md) · [敏感信息反馈](SECURITY.md)

---

<div align="center">
<sub>原作者 乘物游心（L8K7C） · <a href="https://github.com/L8K7C/tianji-microclient">正式原仓库</a><br>本项目与腾讯、支付宝及游戏官方无隶属、合作或背书关系。</sub>
</div>
