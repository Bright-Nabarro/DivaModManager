# DivaModManager

This repository is forked from [enomoto-r02's DivaModManager](https://github.com/enomoto-r02/DivaModManager-by-Enomoto), which is based on [TekkaGB's original DivaModManager](https://github.com/TekkaGB/DivaModManager).

This fork focuses specifically on improving compatibility with Steam Deck and SteamOS, particularly Game Mode under Wine/Proton.

## Changes in This Fork

- Fixed UI flickering in the Manage Mods view when using the Steam Deck trackpad as a mouse. Wine-specific drag-and-drop visual effects and unstable hover-driven interactions were removed to prevent repeated redraws.
- Fixed difficult or rebounding scrolling in SteamOS Game Mode, including mouse-wheel emulation and scrollbar dragging. The application now uses pixel-based scrolling and a Wine-compatible WPF rendering path.

## TODO1 - Songs（第一阶段）

> 实现状态（`select-songs` 分支）：首版的数据扫描、PV ID 冲突展示、按 Mod 来源启停、外部备份与恢复、详情和松散音频预览已经完成。自动回归可运行 `dotnet run --project DivaModManager.SongRegressionTests -c Debug`；SteamOS Game Mode 下的实际音频输出仍需设备验收。

### 可行性结论

该功能可以实现，而且项目中已经存在一套被隐藏的 `Features/Song` 页面骨架、主窗口 Tab 入口和初始化流程。不过现有实现是“每一行 PV DB 配置显示成一行”，冲突检测、数字排序、音频路径和编辑功能都没有真正完成，因此应该保留入口并重写数据层，不应直接在旧的行级模型上继续堆功能。

DivaModLoader 没有提供歌曲级开关。根目录 `config.toml` 的 `priority` 只决定加载哪些 Mod 及其优先级；各 Mod 的 `config.toml` 只有 `enabled`、`include`、`dll` 等 Mod 级配置。因此，取消单首歌曲必须修改该 Mod 的 PV 数据库，首版只对可安全增量合并的 `mod_pv_db.txt` 开放写入，并由 Manager 负责完整备份和恢复。完整替换型 `pv_db.txt`、`mdata_pv_db.txt` 可以参与读取和冲突展示，但首版保持只读，避免移除一条记录后意外破坏基础数据库。

参考：

- [DivaModLoader 配置与 Mod Database 说明](https://github.com/blueskythlikesclouds/DivaModLoader/blob/master/README.md)
- [DivaModLoader 的 Mod 加载顺序与 include 处理](https://github.com/blueskythlikesclouds/DivaModLoader/blob/master/Source/DivaModLoader/ModLoader.cpp)
- [DivaModLoader 的 mod database 路径转换与优先级处理](https://github.com/blueskythlikesclouds/DivaModLoader/blob/master/Source/DivaModLoader/DatabaseLoader.cpp)
- [DivaModLoader 直接从 `pv_` 前缀读取 PV ID 的实现](https://github.com/blueskythlikesclouds/DivaModLoader/blob/master/Source/DivaModLoader/PvLoader.cpp)
- [DivaModLoader v0.0.13 的 PV ID Patch / Song ID Patch 说明](https://github.com/blueskythlikesclouds/DivaModLoader/releases/tag/v0.0.13)

当前测试曲库的诊断结果是：根配置中有 86 个优先级条目，解析到约 1,675 个不同的 PV ID；简单按 `pv_####` 判断会得到 253 个跨 Mod 重叠，但其中大量是汉化、Eden Core 等对已有歌曲的元数据覆盖，不是两个歌包争用歌曲槽位。这说明产品必须先识别“歌曲来源”，再判断 PV ID 是否被多个歌曲来源占用。该数字只用于验证设计，不应写死在程序中。

`mods/_tools` 中的工具证明了无需解包即可读取 `song_name`、`songinfo.*`、`performer.*`、`song_file_name` 并播放松散的 OGG 文件。它的字段提取和音频路径回退逻辑可以参考；其递归扫描、按目录名排除汉化/核心 Mod、Vocaloid 分类等是工具级启发式逻辑，不能直接作为 Manager 或 DML 的加载语义，否则会把备份目录中的 `mod_pv_db.txt` 也读进来。

### 第一阶段功能范围

- 在主窗口顶部启用并改名为 `Songs` 的 Tab，只显示当前 DML 配置实际激活的 Mod 所贡献的歌曲。
- 默认按规范化后的数值 ID 升序排列，支持升序/降序、曲名、Mod、冲突状态和全文搜索。
- 一行代表一个数值歌曲 ID；同 ID 有多个来源时可展开查看每个 Mod 的贡献、优先级、数据库文件和最终生效来源。
- 显示歌曲名、英文名/读音、作曲、作词、编曲、演出角色、可用演唱版本、所属 Mod、主音频和 `another_song` 音频。
- 对 `mod_pv_db.txt` 中的歌曲提供勾选/取消、按来源取消、恢复选中项、恢复整个 Mod 和恢复全部功能。
- 选择歌曲后可以播放未打包的 `.ogg` 等直接音频；没有音频、路径失效或格式不支持时显示明确原因。

### 实现路径

#### 1. 建立与 DML 一致的有效 Mod 清单

1. 使用现有 Tomlyn 读取游戏根目录 `config.toml`，不要用正则解析 TOML。
2. 存在 `priority` 时只读取数组中列出的目录，数组第一项优先级最高；没有 `priority` 时才按目录名排序。
3. 逐个读取 Mod 的 `config.toml`。解析失败时与 DML 一样跳过；`enabled` 缺失时按 `true`；只扫描 `include` 指定的根目录。
4. 在每个 include 根下按 DML 的有效 ROM 布局查找数据库，例如 `rom/mod_pv_db.txt` 和 `rom_steam_*/rom/mod_pv_db.txt`。禁止无约束递归整个 Mod，避免读到 `备份`、`backup`、工具输出或未被 include 的目录。
5. 将该逻辑抽成单一的 `EffectiveModLoadOrder` 服务，Songs、冲突检测和后续其他资源检查共用，避免 UI 状态与 DML 实际加载顺序不一致。

#### 2. 用歌曲聚合模型替换现有行级模型

建议在 `Features/Song` 下拆分以下职责：

- `PvDbDocument`：无损读取文件，保留 BOM、编码、换行符、原始行、注释、空行和每条记录的字节/行位置。
- `SongContribution`：一个 Mod 在一个数据库中对某 ID 提供的全部键值、来源路径、include 根、优先级和文件 SHA-256。
- `SongEntry`：按数值 ID 聚合后的 UI 项，包含有效字段、全部来源、冲突和可播放版本。
- `SongCatalogService`：后台扫描、缓存、取消扫描、刷新和聚合。
- `SongConflictService`：只判断不同歌曲来源是否占用了相同 PV ID；资源只作为识别歌曲来源的证据，不单独报告资源冲突。
- `SongEditService` / `SongBackupService`：取消、恢复、校验和事务写入。
- `SongPreviewPlayer`：音频解码与播放，不让 DataGrid 或页面生命周期直接持有底层播放设备。

解析时只在第一个 `=` 处分割，歌曲键以 `pv_(\d+)` 开头。`pv_002` 和 `pv_2` 的数值身份都应为 ID 2，但必须保存原始 ID 文本供回写。一个歌曲必须聚合它的全部 `pv_ID.*` 行，包括 `another_song.N.*`，不能只用 `song_name` 一行代表歌曲。

首版至少提取：

- `song_name`、`song_name_en`、`song_name_reading`
- `song_file_name`、`another_song.N.song_file_name`
- `another_song.N.vocal_disp_name` 及英文值
- `songinfo.music`、`lyrics`、`arranger`、`manipulator`
- `performer.N.chara`
- `difficulty.*.script_file_name`、`movie_file_name`，只用于判断该来源是否真正提供歌曲内容，不在首版解包或解析内容

#### 3. 冲突范围：只检测 PV ID 歌曲冲突

DIVA 的 PV 数据库以 `pv_####` 作为歌曲/PV 槽位主键。例如 `pv_4163.song_name`、`pv_4163.song_file_name` 和 `pv_4163.difficulty.*` 都属于数值 PV ID 4163。实际样本中没有独立的 `song_id` 或 `pd_id` 字段；社区曾使用 “Song ID Patch” 这个名称，但 DivaModLoader 现在将相关功能称为 “PV ID Patch”，并直接扫描数据库中的 `pv_` 数字。因此 Songs 页面统一使用 **PV ID** 这个名称。

需要特别区分：

- `pv_002` 与 `pv_2` 是同一个数值 PV ID 2，显示时可以保留原始补零格式，但冲突分组必须按整数 2。
- `####` 只是示意，不代表固定四位。DML 连续读取 `pv_` 后的十进制数字并按 `uint32` 处理，支持大于 1000 的 ID；实现不能截成三/四位，也不能把无效的 ID 0 当正常歌曲。
- `another_song.N` 的 `N` 只是父 PV 下的演唱/音频版本索引，不是全局 Song ID。不同 PV 都可以有 `another_song.0`，这不构成冲突。
- `song_file_name` 中的 `pv_XXXX.ogg` 只是音频路径，数字可能与父 PV ID 不同，不能拿文件名当歌曲 ID。例如某个 `another_song` 可以复用另一个编号的音频。
- 谱面、视频、封面、SPR、texture、object、module、stage 等还可能有各自的 ID，但它们不属于本功能的“歌曲冲突”范围。

本功能对歌曲冲突的定义是：**两个或更多当前激活的不同 Mod，都实际提供了一首歌曲，并且这些歌曲占用了相同的数值 PV ID。** 即使曲名相同或音频文件名不同，只要抢占同一个 PV ID，仍然是歌曲冲突；DML 优先级只能决定谁先加载，不能把两个歌曲槽位合并成两个独立歌曲。

为避免把汉化和补丁误判为歌曲，不能仅凭“文件里出现了 `pv_ID`”就认为该 Mod 拥有一首歌。一个 `SongContribution` 至少满足以下条件时才视为“歌曲来源”：

1. 存在主要歌曲定义，如 `song_name`、`song_file_name` 或 `difficulty.*.script_file_name`；并且
2. 在同一个有效 include 根中能找到该 PV 引用的至少一种歌曲核心资源，例如主/备用音频、DSC 谱面或 PV 视频。

这两个条件在 Songs 扫描阶段动态判断，不读取 Mod 名称、不维护汉化包或补丁包黑名单，也不为任何特定 Mod 写例外规则。数据库即使包含完整的 `pv_ID.*` 元数据，只要在同一 include 根中找不到它实际引用的核心资源，就作为被过滤的元数据/补丁记录计数并写入扫描诊断，不进入 Songs 曲目、来源或冲突列表。

检测算法：

1. 按 DML 的实际激活顺序扫描有效数据库，把原始 `pv_####` 规范化成整数 PV ID。
2. 按 `(PV ID, Mod, 数据库路径)` 聚合完整记录，使用“主要定义 + 同 include 根核心资源”规则判断它是否为歌曲来源，其余记录在进入 Songs 目录前过滤。
3. 按数值 PV ID 分组，只统计来自不同 Mod 的歌曲来源。
4. 同一 PV ID 有两个及以上已确认歌曲来源时，显示红色“PV ID 歌曲冲突”。
5. 只有一个歌曲来源时不算歌曲冲突，也不出现在“仅冲突”过滤结果中；已经在扫描阶段过滤的元数据/补丁记录不参与判断。
6. 取消某个歌曲来源后立即重新计算；如果该 PV ID 只剩一个歌曲来源，冲突解除，低优先级歌曲可能成为新的生效项。

冲突详情只围绕歌曲槽位展示：PV ID、各歌曲名称、所属 Mod、数据库相对路径、DML 优先级、主/备用音频是否存在、谱面是否存在、当前预计生效来源。

首版明确不检测以下内容：相同音频文件名或资源路径、`another_song.N` 索引重复、数据库键值差异、缩略图覆盖、SPR/texture/object/module/stage/motion ID，以及一般文件替换冲突。这些问题即使存在，也不能在 Songs 页标成“歌曲冲突”。

#### 4. 单曲取消、备份与 Restore

单曲复选框控制的是“这个来源对该 ID 的贡献”。普通 ID 主行可直接控制唯一来源；冲突 ID 展开后允许逐来源控制，避免用户为了处理一个冲突把所有同 ID 来源一起删掉。

取消歌曲时，不删除资源文件，也不重写整个数据库格式；只给目标 `pv_ID.*` 活跃行增加 Manager 专用注释前缀，例如：

```text
# DMM-SONG-DISABLED:<operation-id> pv_4163.song_name=...
```

扫描器同时识别该标记，因此重启 Manager 后仍能看到未勾选歌曲并重新启用。恢复时只移除 Manager 自己生成的前缀，绝不取消用户原有注释。

每次写入必须执行以下事务：

1. 确认目标是有效 include 根内的 `mod_pv_db.txt`，路径不能逃逸到 Mod 外；游戏运行中禁止修改。
2. 读取原始字节并记录 SHA-256、长度、编码/BOM、换行符、Mod、相对路径和目标 ID。
3. 修改前把完整原文件复制到 `config/SongBackups/<game>/<mod-hash>/<timestamp>/`，并写入 `manifest.json`。备份放在 Manager 配置目录，不能只放在 Mod 内，以免更新或删除 Mod 时一起丢失。
4. 在目标文件同目录生成临时文件，保持非目标字节、编码和换行不变；重新解析并确认只改变了目标 ID 后再原子替换。
5. 写入失败时自动回滚；写入成功后记录新 SHA-256 和操作历史，再刷新 Songs 数据。
6. 如果 Mod 更新、用户手改或文件指纹与 manifest 不一致，停止自动套用旧行号，提示用户选择“恢复原始快照”或“基于新文件重新应用”，不能静默覆盖。

Restore 至少提供：恢复所选来源、恢复当前数据库、恢复当前 Mod、恢复全部，以及打开备份目录。恢复完整快照后 SHA-256 应与备份一致；备份历史默认不自动清理。

`pv_db.txt` 和 `mdata_pv_db.txt` 首版只读并在复选框处说明原因。以后只有在验证其实际加载/回退语义并具备同等级恢复测试后，才开放写入。

#### 5. 无需解包的预览

预览面板从松散数据库和文件中展示：歌曲 ID、名称、翻译/读音、作曲/作词/编曲、演出角色、所属 Mod、数据库来源、主版本和 `another_song` 版本。音频路径先相对 include 根解析；失败时可以按文件名在当前 Mod 内回退搜索，但多个同名结果必须报告歧义，不能随便选第一个。

“歌手”字段需要如实处理：`songinfo.music` 是音乐署名，`performer.N.chara` 是游戏内演出角色，都不一定是实际歌手。只有 `another_song.N.vocal_disp_name` 等明确字段存在时显示为“演唱/版本”；否则显示“未提供”，并把 performer 单独标成“演出角色”。

当前曲库主要是 OGG。WPF `MediaElement` 依赖系统编解码器，在 Wine/Proton 下不适合作为唯一方案。先做独立播放 PoC，优先考虑 [NAudio](https://github.com/naudio/NAudio) 配合 [NAudio.Vorbis/NVorbis](https://github.com/NVorbis/NVorbis) 解码 OGG，并把输出后端封装起来；必须在 Windows 和 SteamOS Game Mode 下验证播放、暂停、拖动进度、切歌和页面关闭后的资源释放。若 Wine 输出后端不可用，UI 应保留元数据预览并明确禁用播放，不能导致 Songs 页失效。

#### 6. UI、性能与刷新

- 启用现有隐藏的 Song Tab 并改为 `Songs`，但重做其内容；旧 `SongTabView` 的行级 DataGrid 和空的 `SongConflict` 不继续作为核心模型。
- 左侧为虚拟化 DataGrid：勾选、状态、数值 ID、歌曲名、演唱/版本、Mod、冲突、音频；右侧为详情和播放器。
- 默认数值 ID 升序，点击表头切换方向。不能按字符串排序，否则 `100` 会排在 `20` 前面。
- 提供“仅冲突”“仅已取消”“仅可播放”“按 Mod”过滤以及 Refresh。进入页面异步加载，离开页面停止播放和取消未完成扫描。
- 以数据库文件的路径、长度、最后修改时间和 SHA-256 做缓存键；大量文件解析放后台线程，ObservableCollection 更新回到 UI 线程。
- 保持 Steam Deck 已采用的像素滚动、稳定 hover 和 Wine 渲染路径，Songs 页不重新引入拖拽装饰器或 hover 驱动的大面积重绘。

#### 7. 建议实施顺序和验收标准

1. 先完成只读 `EffectiveModLoadOrder`、无损解析器、歌曲聚合和 ID 数值排序。
2. 加入仅基于 PV ID 的歌曲冲突检测，使用翻译覆盖、真实双歌包占用同一 PV ID、补零 ID、资源缺失和 `another_song` 五类夹具测试。
3. 完成备份、标记式取消、重新启用和全部 Restore；加入异常中断、只读文件、文件被外部更新、零填充 ID、UTF-8/BOM/CRLF/LF 的往返测试。
4. 加入预览面板和 OGG 播放 PoC，再完成 Windows 与 SteamOS Game Mode 实机验证。
5. 最后开放顶部 `Songs` Tab，并补充用户确认文案和备份入口。

第一阶段完成标准：页面只展示 DML 实际激活路径中的歌曲，不读取 `_tools` 或备份目录；PV ID 数值排序正确；歌曲冲突能指出占用同一 PV ID 的歌曲来源和生效优先级，元数据覆盖不误报；取消后重启仍保持状态；Restore 能逐字节恢复原文件；至少一批 OGG 在 Windows 和 SteamOS Game Mode 可稳定播放。

## TODO2 - Songs 高级功能（远期，暂不深入研究）

以下功能依赖游戏资源格式、解包工具和更大范围的交叉引用，暂不纳入 TODO1：

- 解析 FARC、sprite database 和 `spr_sel_pvtmb_*.farc`，根据 PV/SPR 映射提取歌曲封面；生成缓存缩略图并跟随 Mod 文件哈希失效。
- 从 USM 视频中抽取代表帧，作为没有独立封面的歌曲预览；后续再考虑短视频预览。
- 解析 DSC 谱面，展示难度、Note 数、时间轴和谱面摘要。
- 根据 `sabi` 等预览时间字段生成试听片段、波形和响度归一化，而不是默认从歌曲开头播放。
- 显示歌词、PV 视频、舞台、模块、动作、缩略图和数据库之间的依赖图，并检测缺失资源。
- 为压缩包内资源建立按需解包与缓存层，限制磁盘占用并提供缓存清理。
- 自动重映射冲突歌曲 ID，并同步修改 PV DB、谱面、缩略图、sprite/texture/object database 和所有文件名/引用。该功能风险很高，必须在掌握完整引用关系后单独设计，不能用简单文本替换实现。
- 批量歌曲预设、按歌曲生成 Loadout、导入/导出选择清单，以及 Mod 更新后的选择迁移。

TODO2 目前仅作为方向记录；开始实现前需要针对 MikuMikuLibrary、FARC/SPR/USM/DSC 格式和 DML 新版缩略图加载规则另做专项研究。
