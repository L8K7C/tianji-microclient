<div align="center">
<h1>Tianji MicroClient</h1>
<p><strong>tianji-microclient · C# Community Edition</strong></p>
<p>The original interface, with inspectable battle counters, bloodline mechanics and replay logic.</p>
<p><a href="README.md">简体中文</a> &nbsp;|&nbsp; <strong>English</strong></p>
<p><code>Windows</code> &nbsp; <code>.NET 8</code> &nbsp; <code>WinForms</code> &nbsp; <code>Source-available · Non-commercial 1.0</code></p>
<p><a href="#quick-start">Quick start</a> · <a href="#developer-guide">Development</a> · <a href="CHANGELOG.md">Changelog</a> · <a href="#community">Community</a> · <a href="SUPPORT.md">Support</a></p>
</div>

---

> **Scope** · Game login, private services, game assets and databases are excluded.

<div align="center">
<img src="https://github.com/user-attachments/assets/b8015399-5c1c-4fc2-9d64-a181446d9eff" width="860" alt="Original launcher · original star-map fallback when the snow artwork is not supplied">
<p><sub>Original launcher · original star-map fallback when the snow artwork is not supplied</sub></p>
</div>

<details>
<summary>Expand the complete main-window preview</summary>

<img src="https://github.com/user-attachments/assets/07b5b9d1-eabc-463d-82db-29b178399136" width="860" alt="Disconnected preview of the original main window">

The game area is a placeholder. Missing portraits/images use original fallback graphics. This preview does not imply a connected game session.

</details>

## Quick start

On Windows, install the **.NET 8 SDK** and run these commands from the repository root. NuGet needs a package source or a populated local cache.

```powershell
dotnet build Tianji.csproj -c Release --artifacts-path tmp/build
.\tmp\build\bin\Tianji\release\Tianji.exe
```

Keep the entire output folder. Append `--preview` to the executable to open the main window directly or `--capture` to generate local previews. Local settings live in `community-data/` beside the executable.

For a local report, select **Replay Assistant → Open recording** (回放助手 → 打开录像) and choose a compatible JSONL file. Select **Mirror** before opening to switch sides. Bring your own authorized recordings and data tables.

## Feature scope

| Area | What you can inspect |
| --- | --- |
| Interface | Original launcher, toolbar, main window and helper panels |
| Battle state | Counters, bloodline marks, summaries and lineups for both sides, including benched pets |
| Offline reports | Replay parsing, turn settlement, snapshot updates and mirrored reports. In-game animation playback is excluded. |
| Helpers | Battle, pet, appearance and entertainment panels. Appearance rules are edited locally. Only the user's own rank is cached. |

Game login, ticket renewal, private services, membership features, opponent caching, automatic lookups, fallback capture, resource replacement, certificate installation and hosts proxies are excluded. Some online hooks, data modification and automation source remains. A visible control does not guarantee an operational online feature or authorization to use it.

## Developer guide

```mermaid
flowchart LR
    A[Local JSONL] --> B[ReplayPlan] --> C[BattleReplay]
    C --> D[Turn settlement] --> E[Snapshot]
    E --> F[Counters and marks]
    E --> G[Battle report]
    style D fill:#282322,stroke:#d8ad62,color:#fff1cf
```

Start with [Program.cs](Community/Program.cs) for startup or [CombatRound.cs](Tianji/Core/Combat/CombatRound.cs) for mechanics. Build [Tianji.csproj](Tianji.csproj) for the full interface. Register new application files explicitly in the project and the [file allowlist](.gitignore).

| Task | Guides in Chinese |
| --- | --- |
| Build and navigate | [Build](docs/BUILD_STATUS.md) · [Development](docs/DEVELOPMENT.md) · [FAQ](docs/FAQ.md) |
| Trace a turn | [Mechanics](docs/MECHANICS.md) · [Replay](docs/REPLAY.md) · [Tests](docs/TESTING.md) |
| Plan a change | [Contributing](CONTRIBUTING.md) · [Roadmap](docs/ROADMAP.md) · [Changelog](CHANGELOG.md) |
| Check scope | [Resources](docs/EXCLUDED_MODULES.md) · [Usage](docs/GITHUB_PREVIEW.md) · [Security](SECURITY.md) |

Keep credentials, recordings, logs, game assets, databases and build outputs out of commits.

## Source license · 1.0

The license permits non-commercial modifications, requires author/upstream attribution and complete corresponding source for publicly provided modified versions, requires separate written permission for commercial use, and prohibits impersonation.

**Effective December 27, 2026.** This custom source-available license restricts commercial use and is not labeled MIT, GPL or OSI-approved open source. Third-party and contributor rights are not automatically transferred by it.

[Full license in Chinese](LICENSE)

## Community

Join **天机微端（内部群）** on QQ to discuss C# development, pet mechanics and replay analysis.

Scan the code in QQ or search for group **1125266802**.

<img src="https://github.com/user-attachments/assets/18c08dff-714e-41ec-a36f-a13335f90baf" width="260" alt="Tianji QQ group QR code">

[View original image](docs/community/qq.png)

## Support the author

Voluntary support is welcome. It is not required for use or modification under the license, and does not purchase features, services, commercial authorization or official endorsement.

<details>
<summary>Alipay voluntary support · expand</summary>

<img src="https://github.com/user-attachments/assets/0c08b32f-4279-412c-9bd9-54d229fcf0c3" width="240" alt="Author-provided Alipay QR code for voluntary support">

[Open the original QR image](https://github.com/user-attachments/assets/0c08b32f-4279-412c-9bd9-54d229fcf0c3)

Verify the actual recipient in Alipay. The original image is unchanged. Its underlying payment identifier has not been decoded or separately listed.

</details>

[Support details](SUPPORT.md)

## Documentation

[Build notes](docs/BUILD_STATUS.md) · [Third-party notices](THIRD_PARTY_NOTICES.md) · [Contributing](CONTRIBUTING.md) · [Sensitive-data reporting](SECURITY.md)

---

<div align="center">
<sub>Original author 乘物游心 (L8K7C) · <a href="https://github.com/L8K7C/tianji-microclient">Official repository</a><br>Not affiliated with or endorsed by Tencent, Alipay or the game operator.</sub>
</div>
