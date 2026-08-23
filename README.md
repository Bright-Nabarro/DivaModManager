# DivaModManager

This repository is forked from [enomoto-r02's DivaModManager](https://github.com/enomoto-r02/DivaModManager-by-Enomoto), which is based on [TekkaGB's original DivaModManager](https://github.com/TekkaGB/DivaModManager).

This fork focuses specifically on improving compatibility with Steam Deck and SteamOS, particularly Game Mode under Wine/Proton.

## Changes in This Fork

- Fixed UI flickering in the Manage Mods view when using the Steam Deck trackpad as a mouse. Wine-specific drag-and-drop visual effects and unstable hover-driven interactions were removed to prevent repeated redraws.
- Fixed difficult or rebounding scrolling in SteamOS Game Mode, including mouse-wheel emulation and scrollbar dragging. The application now uses pixel-based scrolling and a Wine-compatible WPF rendering path.

## Songs

`Songs` 页面用于查看当前 DivaModLoader 配置实际加载的歌曲。页面遵循游戏根目录 `config.toml` 的 Mod 优先级、各 Mod 的启用状态和 `include` 路径，一行代表一个规范化后的数值 PV ID，并默认按 PV ID 升序显示。

### 功能介绍

- 扫描当前激活 Mod 中的 `mod_pv_db.txt`、`pv_db.txt` 和 `mdata_pv_db.txt`，显示歌曲名称、来源 Mod、加载优先级、音频和 DSC 谱面信息。
- 支持搜索、按列排序、仅显示冲突项和手动刷新。`pv_002` 与 `pv_2` 会按同一个数值 PV ID 2 处理。
- 动态识别真正的歌曲来源，不根据 Mod 名称建立黑名单或特殊规则。一个来源必须同时具备主要歌曲定义，并且能在同一个有效 `include` 根内找到其引用的音频、DSC 谱面或 PV 视频等核心资源。只有名称翻译或元数据的汉化/补丁不会进入歌曲列表。
- 只检测歌曲的 PV ID 冲突：两个或以上当前启用的不同 Mod 都实际提供歌曲，并占用相同数值 PV ID 时，才会报告冲突。音频文件名、`another_song.N`、SPR、texture、object、module、stage 等其他资源 ID 不在该状态的检测范围内。
- 对可编辑的 `mod_pv_db.txt` 来源提供单曲启用和停用。复选框只暂存选择，不会立即刷新或写文件；可连续修改多首歌曲，再通过 `Apply (N)` 一次提交，或通过 `Discard` 放弃全部待提交项。只有一个来源时可以使用表格左侧复选框；存在多个来源时，需要在右侧来源列表中分别操作。
- `pv_db.txt` 和 `mdata_pv_db.txt` 会参与读取和冲突显示，但保持只读，避免破坏完整替换型数据库。
- 首次提交歌曲修改时会显示侵入式修改确认；首次提交成功并留下修改历史后不再重复提示。仅浏览页面或生成自动基线不算侵入式修改。
- 游戏进程运行时禁止修改歌曲数据库。如果数据库在扫描后被 Mod 更新或其他工具修改，Manager 会停止写入并要求刷新，避免覆盖外部变更。
- 选择歌曲后，右侧面板会按 DML 加载顺序列出全部 Mod 来源，并标注 `Enabled`、`Disabled`、`Partial` 和当前 `Effective` 来源。
- 右侧预览显示歌曲名称、英文名/读音、作曲、作词、编曲、演出角色、演唱版本、歌曲资源大小、数据库路径等无需解包的信息，并可播放实际存在的主音频或 `another_song` 音频。歌曲大小按该来源实际存在且被引用的音频、DSC 和 PV 视频去重求和，以 MB 显示。
- 播放进度条支持点击任意位置直接跳转和连续拖动；切换主音频/演唱版本时保留同一播放时间点。音量使用 PCM 软件增益，不依赖 SteamOS/Wine 中可能缺失的 WinMM `waveOutSetVolume`。

### 备份与恢复

- 第一次进入 `Songs` 时，会为当前启用 Mod 中尚无备份的歌曲数据库生成完整自动基线；之后启用新的 Mod 时，也会在其配置生效后补齐基线。
- 所有新备份统一保存在 `config/backup/Songs`，按游戏、Mod、数据库以及 `baseline`/`history` 分层。数据库内容版本以 SHA-256 区分，相同版本不会重复生成自动基线。
- 每次 `Apply`、Songs Loadout 读取或 Restore 真正写入数据库前，都会先保存完整原始字节和校验清单。`Apply` 和 Songs Loadout 跨多个数据库时会先全部验证和备份，失败时回滚已经替换的文件。
- Songs 扫描会同时读取当前 PV 数据库和通过 SHA-256 校验的 Manager 历史快照。若某个 PV 已从当前 TXT 中消失，但备份清单确认它曾被 Manager 设为停用，该来源仍会以未勾选的 `Disabled (Backup)` 状态显示；重新勾选并 Apply 时只补回该 PV 的完整记录，不覆盖当前文件中的其他变化。
- 新生成的历史清单会记录批量操作中每个 PV 提交后的勾选状态，供后续扫描准确区分停用歌曲和普通 Mod 更新。快照损坏或哈希不匹配时不会用于目录重建或恢复。
- 旧版 `config/SongBackups` 会迁移到新目录下的 `legacy-import`，原有恢复记录仍可读取。
- `Restore` 菜单可恢复所选数据库、重新启用所选 Mod 中由 Manager 停用的歌曲，或重新启用全部由 Manager 停用的歌曲；`Backups` 可直接打开统一备份目录。整库恢复优先使用与当前文件历史链匹配的快照；历史已分叉时，可在明确确认后改用最新的完整有效快照，并会先把当前文件再备份一份以便撤销。

### Songs Loadout

- 顶部可输入名称并点击 `Save`，把当前每个可编辑歌曲来源的 `Enabled` 状态保存到 `config/loadouts/Songs`；从下拉列表选择已有名称即可读取。
- Songs Loadout 比 Mods Loadout 更严格。读取前会逐项比较所有已启用 Mod 及其 DML 优先级顺序，即使某个启用 Mod 本身不提供歌曲文件，也必须与保存时一致。
- 启用 Mod 完全一致后，还会比较可编辑歌曲来源的完整集合（来源 Mod、数据库相对路径和 PV ID）。缺少来源、出现新来源或来源集合不一致时，读取会在写入任何文件前拒绝。
- 通过校验后，只写入与 Loadout 目标状态不同的歌曲来源；同一数据库中的多首变化会合并为一次备份和一次替换。

### 表格列说明

| 列 | 作用 |
| --- | --- |
| `Enabled` | 表示歌曲来源提交后的目标状态。勾选只进入待提交状态，需点击 `Apply (N)` 才会备份并写入；多来源歌曲需要在右侧逐来源操作，只读数据库不能修改。 |
| `PV ID` | 歌曲在 PV 数据库中的数值 ID，也是歌曲冲突检测使用的唯一歌曲槽位标识。 |
| `Idx` | 按当前生效来源的 `song_name_reading` 显示游戏使用的十个五十音分类（`あ` 至 `わ`）。片假名、浊音、半浊音和小假名会归入对应的清音分类；英文和罗马字读音按首字母对应的发音分类，缺少有效读音时显示 `其他`。 |
| `Name` | 当前预计生效来源提供的歌曲名称；没有名称时显示对应 PV ID。名称按数据库原文显示，Manager 不自动翻译。 |
| `Mod Source` | 提供该 PV ID 歌曲的全部 Mod，按照 DML 加载优先级排列。停用的来源仍会保留显示，以便重新启用。 |
| `Priority` | 当前预计生效来源在 DML 加载顺序中的位置，从 1 开始；数值越小，加载优先级越高。 |
| `Audio` | 当前预计生效来源是否存在可直接预览的主音频或备用音频。 |
| `DSC` | 当前预计生效来源实际存在的 DSC 谱面文件数量。 |
| `Sources` | 当前仍处于启用状态、并实际提供该 PV ID 歌曲的不同 Mod 数量。 |
| `Status` | 显示 PV ID 歌曲冲突和待提交状态。同一 PV ID 有两个或以上启用歌曲来源时显示 `PV ID CONFLICT`；复选框状态尚未 Apply 时显示 `PENDING`。 |

## TODO - Songs 高级功能

以下功能尚未实现，需要进一步研究游戏资源格式、解包工具和更大范围的交叉引用：

- 解析 FARC、sprite database 和 `spr_sel_pvtmb_*.farc`，根据 PV/SPR 映射提取歌曲封面；生成缓存缩略图并跟随 Mod 文件哈希失效。
- 从 USM 视频中抽取代表帧，作为没有独立封面的歌曲预览；后续再考虑短视频预览。
- 解析 DSC 谱面，展示难度、Note 数、时间轴和谱面摘要。
- 根据 `sabi` 等预览时间字段生成试听片段、波形和响度归一化，而不是默认从歌曲开头播放。
- 显示歌词、PV 视频、舞台、模块、动作、缩略图和数据库之间的依赖图，并检测缺失资源。
- 为压缩包内资源建立按需解包与缓存层，限制磁盘占用并提供缓存清理。
- 自动重映射冲突歌曲 ID，并同步修改 PV DB、谱面、缩略图、sprite/texture/object database 和所有文件名/引用。该功能风险很高，必须在掌握完整引用关系后单独设计，不能用简单文本替换实现。
- Songs Loadout 的导入/导出、重命名、删除、跨 Mod 更新迁移和差异预览。

TODO 目前仅作为方向记录；开始实现前需要针对 MikuMikuLibrary、FARC/SPR/USM/DSC 格式和 DML 新版缩略图加载规则另做专项研究。
