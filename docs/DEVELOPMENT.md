# 开发文档（DEVELOPMENT.md）

> 本文档面向**开发者与贡献者**，收录存档格式、数据来源、内部判据推理、性能与设计说明、开发环境命令等全部技术内容。
> 普通使用者请阅读 [README.md](../README.md)；架构设计见 [ARCHITECTURE.md](ARCHITECTURE.md)，产品需求见 [PRD.md](PRD.md)。

---

## 存档格式与兼容性

ETS2 的存档以 **SII 格式** 存储，常见有四种变体：

1. **明文 SII**：以 `SiiNunit` 开头的纯文本格式。
2. **zlib 压缩 SII**：对明文 SII 进行 zlib 压缩；解压后即得到明文 SII 文本。
3. **加密 SII（现代版本默认）**：`ScsC` 容器 = 56 字节头（魔数 / 32 字节 HMAC / 16 字节 IV / 明文长度）+ AES-256-CBC 密文；解密后再 zlib 解压。
4. **二进制 SII**：`BSII` 载荷（结构定义块 + 数据块），是加密存档解密解压后的实际内容。

Ets2SaveEditor 会自动识别上述格式：`ScsC` → AES-256-CBC 解密 → zlib 解压 → `BSII` 二进制解码 → 明文 SII 文本；全程使用 .NET 托管代码（`System.Security.Cryptography.Aes` / `System.IO.Compression.ZLibStream`），**零额外依赖**。

保存时统一写回**明文 `SiiNunit` 文本**：无论原存档是加密 `ScsC`、zlib 还是 BSII 二进制，保存后都是明文 SII 文本（不保留原格式、不重新加密、不重算 HMAC）。明文改值能被游戏读到，是**社区长期实测有效的经验性兼容**（SCS 论坛 2024-05-20 有「主 `game.sii` 解密成明文 → 改值 → 加载生效」的直接实测），并非 SCS 官方承诺的既定行为；前提是**游戏已完全重启、且该存档未被本次会话缓存读过**（ETS2 1.50+ filesystem cache）。官方缓存帖未提 HMAC，HMAC 密钥与算法均未公开，因此不把「游戏读明文不校验 HMAC」「下次自动保存会重新加密」当作官方事实。由于原始加密档的 HMAC 密钥未公开、不可再生，覆盖加密源文件前仍会**强制备份**为 `<name>.sii.bak.<yyyyMMddHHmmssfff>`（毫秒精度 + 重名自动追加序号，**绝不覆盖已有备份** —— 原始加密存档不可再生，备份是唯一安全网）。写入采用「同目录临时文件 + 原子替换」，中途崩溃不会留下半截的 `game.sii`。

> 补充：`g_save_format 2/3` 不会让游戏写出裸明文 `game.sii`。它只是把 `ScsC` 容器的**内层 payload** 从二进制 BSII 换成 SiiNunit 文本，**外层仍是 AES 加密容器**；SCS 官方 Wiki 只有 `g_save_format`，不存在 `s_save_format`。因此 `g_save_format` 不是产出可读存档的办法，游戏也从来不会自己写出裸明文 `game.sii`。要得到可读存档，只能由外部工具解密后写明文（本工具即如此），并按下节的缓存规避步骤让游戏看到改动。

> 说明：参考项目的原生 `SII_Decrypt.dll` 共支持 4 种格式（明文 / 加密-zlib / 二进制 / 3NK）。本项目现已覆盖 **明文 / zlib / 加密(ScsC) / 二进制(BSII)** 四种；**3NK** 格式解析作为后续工作，已在「路线图」中注明。

---

## 技术栈

| 类别 | 选型 |
| --- | --- |
| 语言 / 运行时 | C# / .NET 8 |
| 桌面框架 | WPF（Windows，需 `net8.0-windows`） |
| 架构模式 | MVVM（使用 `CommunityToolkit.Mvvm` 源码生成器） |
| 压缩处理 | `System.IO.Compression.ZLibStream`（托管 zlib 解压） |
| 第三方依赖 | 仅 `CommunityToolkit.Mvvm`（UI 层）；Core 类库零依赖 |
| 代码托管 | GitHub（开源，MIT 许可证） |

---

## 性能：存档查找走索引

真实存档有 **16000 多个 SII 单元**（`game.sii`），而「卡车 / 挂车所属车库」「挂车型号（按 id 找 `trailer_def`）」这类查询原本是**每次都线性扫描全部单元**。
现在 `SiiDocument` 在解析完成后立刻建立三张索引：

| 索引 | 用途 | 复杂度 |
| --- | --- | --- |
| `id → 单元` | `GetUnitById(id)` | O(1) |
| `类型 → 单元列表` | `GetUnitsByType(type)` | O(1) + 结果拷贝 |
| `车辆/挂车 id → 车库 id` | `Vehicle.GarageId` / `Trailer.GarageId` | O(1) |

在真实存档（16697 个单元）上的实测（Release，单线程）：

| 场景 | 修复前 | 修复后 |
| --- | --- | --- |
| 卡车表格首次渲染（36 辆车解析所属车库） | 7.5 ms | **1.1 ms** |
| 每次刷新（重新渲染卡车表格） | 6.4 ms | **0.012 ms** |
| 按 id 查询 ×100 | 10.9 ms | **0.16 ms** |
| 按类型查询 ×100 | 10.3 ms | **0.08 ms** |

> 单元的**属性**可以在保存过程中随意修改（改的是值，不是 id），索引始终有效；
> 新增 / 删除单元请走 `SiiDocument.AddUnit` / `RemoveUnit`，它们会同步维护索引。

---

## 目录结构

```text
Ets2SaveEditor/
├── .gitignore
├── LICENSE
├── README.md
├── Ets2SaveEditor.sln                  # 解决方案（含 Core / WPF / Tests 三个项目）
├── docs/
│   ├── PRD.md                          # 产品需求文档（目标、用户故事、需求池）
│   ├── ARCHITECTURE.md                 # 架构设计（类图、时序图、任务分解）
│   └── DEVELOPMENT.md                  # 开发文档（本文档：格式、数据来源、内部判据、开发环境）
├── src/
│   ├── Ets2SaveEditor.Core/            # 类库（net8.0，零第三方依赖）
│   │   ├── Common/Constants.cs         # SII 头、各 unit 类型名常量
│   │   ├── Sii/                        # SII 解析 / 序列化（无损透传）
│   │   │   ├── Model/                  # SiiValue / SiiAttribute / SiiUnit / SiiDocument
│   │   │   ├── SiiFormatDetector.cs    # 明文 / zlib / 加密(ScsC) 自动识别、解密与解压
│   │   │   ├── SiiParser.cs            # 行解析（未知字段原样保留）
│   │   │   └── SiiSerializer.cs        # 无损写回
│   │   ├── Domain/                     # 领域模型
│   │   │   ├── SaveFile.cs             # 加载 / 保存（含备份）、聚合访问器
│   │   │   ├── IUnitCollection.cs
│   │   │   └── TypedUnits/             # 类型化便捷读写层
│   │   │       ├── Bank.cs             # 金钱 / 贷款
│   │   │       ├── Player.cs           # 经验 / 等级 / 技能（等级表取自游戏 def.scs）
│   │   │       ├── Garage.cs           # 状态 / 位置 / 升级 / 购买
│   │   │       ├── Vehicle.cs          # 磨损 / 燃油 / 修理 / 加油
│   │   │       ├── Trailer.cs          # 磨损 / 修理
│   │   │       ├── Company.cs          # 货运公司（持有 job_offer 数组）
│   │   │       ├── JobOffer.cs         # 货运任务（目标公司、货物、报酬估算）
│   │   │       └── Economy.cs          # 已访问城市
│   │   ├── GameData/                   # 内置游戏数据（城市 / 货物 / 公司）
│   │   │   ├── CityCatalogue.cs       # 334 座城市（中英文对照）
│   │   │   ├── CargoCatalogue.cs      # 431 项可选货物清单 + 实测单位费率
│   │   │   └── JobIncomeEstimator.cs  # 报酬 / 每公里报酬估算
│   │   └── Persistence/                # 存档位置探测 / 备份服务
│   └── Ets2SaveEditor/                 # WPF 应用（net8.0-windows，MVVM）
│       ├── App.xaml(.cs)               # 应用入口 + 全局异常处理
│       ├── MainWindow.xaml(.cs)        # 菜单 / 右侧「档案与存档」面板 / 8 标签页 / 状态栏
│       ├── ViewModels/                 # Main / Profile / Garages / Truck / Trailer
│       │                               #   / FreightMarket / Cargo / Cities / Settings
│       │                               #   + SaveProfileItem（档案分组、友好档案名）
│       ├── Views/                      # 对应 8 个标签页的 XAML 视图
│       ├── Services/DialogService.cs   # 文件/文件夹选择、消息框
│       └── Converters/WearToColorConverter.cs  # 磨损 → 颜色画刷
├── tests/
│   └── Ets2SaveEditor.Tests/           # 端到端集成测试（合成存档全链路验证）
└── tools/
    ├── extract_level_xp.py             # 从游戏 def.scs 提取权威等级表（游戏升级后重跑）
    └── extract_names.py               # 从 def.scs + dlc_*.scs + locale.scs 提取货物/品牌显示名
```

---

## 从源码构建与运行

> **前置要求**：Windows 操作系统 + [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。WPF 项目依赖 Windows 桌面运行时（`net8.0-windows`），因此**仅支持 Windows 构建与运行**。

```text
# 1. 克隆仓库
git clone https://github.com/Inliang/Ets2SaveEditor.git
cd Ets2SaveEditor

# 2. 还原依赖并构建整个解决方案
dotnet restore
dotnet build Ets2SaveEditor.sln -c Release

# 3. 运行 WPF 应用（GUI）
dotnet run --project src/Ets2SaveEditor

# 4.（可选）运行端到端集成测试
dotnet run --project tests/Ets2SaveEditor.Tests
```

构建成功后，在「文件」菜单中选择「打开文件」或「打开文件夹」，定位到 ETS2 的存档目录（存档路径见 [README.md §存档在哪](../README.md)），即可开始编辑。

---

## 自动化验证一律用副本（开发者须知）

> ⚠️ 任何自动化程序 —— 离屏渲染、截图工具、探针、性能基准、UI 回归 —— **都必须指向临时目录里的存档副本**，绝不能指向 `Documents\...\profiles\...\save\` 下的真实存档。本工具保存时**一律写回明文 SiiNunit 文本**（v0.0.16 起，不保留原格式、不重新加密），但原始加密存档仍不可再生（HMAC 密钥未公开）—— 一旦有**其它**程序往真实存档上写了哪怕一把，用户的加密原档就可能被顶替。更关键的是：**即使程序本身不调用保存，只要它加载了真实存档并渲染界面，就存在触发写入的路径**，不能依赖「我知道它不会写」。仓库里的 `[nosavepath]` 断言会扫描源码、禁止硬编码真实存档路径；自动化脚本还应在运行前后比对真实存档的 `sha256sum`，让「验证没有副作用」可证伪。

详见 [ARCHITECTURE.md §7](ARCHITECTURE.md)。

---

## 等级换算表的数据来源

游戏**不存等级**，存档里只有累计经验值 `economy.experience_points`，等级需要按游戏自己的曲线换算。
这条曲线定义在游戏安装目录 `def.scs` 内的 `xp_level_data` 块：

```
# experience points to the next level
level_xp[0]: 200      # ← 增量语义：从等级 i 升到 i+1 所需 XP，不是累计值
...
level_xp[29]: 6800
```

本工具内置的等级表即由此提取（前 30 项用 `def.scs` 原值，30 级之后游戏沿用最后一项 6800，
累加到 100 级恰为 575,700 XP）。三重交叉验证：

1. 增量累加后与公开等级表逐级比对，L1..L17 共 **17/17 精确匹配**；
2. 累加到 L100 = 99,700 + 70 × 6,800 = **575,700**，与 100 级（Divine Champion）门槛精确相等；
3. 真实存档 `experience_points = 252,508` 推导为 **52 级**，与游戏内显示一致。

> ⚠️ 网上流传的**分段**等级门槛表（如「50 级需 249,700 XP」）是**旧版本数据**，与当前游戏曲线
> 存在 100~14000 XP 的偏差，不要据以校准。本工具以游戏自身 `def.scs` 为准。

游戏版本升级后，用下面的命令重新提取并同步到 `Player.cs`：

```bash
python tools/extract_level_xp.py "<ETS2 安装目录>/def.scs"
```

脚本会解压归档、解析 `level_xp[]`、展开累计门槛表，并跑三项自校验（满级门槛、公开表逐级比对、
真实存档实测值），输出「全部校验通过」方可用于更新。

---

## 显示名（货物 / 品牌）的数据来源

游戏存档里存的全是 **token**（`cargo.gummy_bears`、`company.permanent.acc`），
可读名称在游戏自己的数据文件里：

| 文件 | 内容 | 提取结果 |
| --- | --- | --- |
| `def.scs` | 定义表（`cargo_data`、`company_permanent` …） | 货物 397 项、品牌 138 项 |
| `dlc_*.scs` | 各 DLC 的定义（万圣节、农用机械、工程车…） | 再加 92 项货物 |
| `locale.scs` | 本地化字符串（`key[]` / `val[]`） | 英文 5482 条（其中 `cn_*` 425 条） |

几张表在 `tools/extract_names.py` 里关联起来（定义里的 `@@cn_xxx@@` 占位符会被换成
实际名称），结果内嵌进 `src/Ets2SaveEditor.Core/GameData/GameNames.cs`，
因此程序**不依赖**运行时能否读到游戏安装目录。

游戏版本升级后重新提取：

```bash
python tools/extract_names.py "<ETS2 安装目录>" game_names.json
```

> **货物目录 = `def.scs` + 全部 `dlc_*.scs` 的 `cargo_data`（489 项）**。
> 只扫 `def.scs` 会漏掉 92 项 DLC 货物（`cargo.disc_harrows`、`cargo.driller`、
> `cargo.cable_reel` …）。DLC 里的货物名是 `@@cn_xxx@@` 占位符，而且**键名与
> token 尾段并不一致**（`cargo.art_dumper` → `@@cn_articulated_hauler@@`），
> 所以只能靠占位符本身去查 `locale.scs`，不能按 token 尾段猜。

> **货物显示名是四级查表**：
> ① `GameNames.Cargo`（权威表，489 项）→
> ② `GameNames.LocalizedCargo`（本地化兜底，来自 `locale.scs` 的 `cn_*` 键，425 项）→
> ③ 游戏改名的旧 token（`cargo.x_apaints` → 试它的过时变体 `cargo_obsole.x_apaints`）→
> ④ token 的可读形式（`cargo.haulie` → "Haulie"）。
> 存档是**历史累积**的，里面可能有当前游戏版本已经不认的旧 token，这四级保证它们
> 也显示得可读，而不是空白或一串看不懂的下划线。

> **同名会被消歧**：英文本地化里「散装 / 箱装 / 罐装」是同一个名字
>（Apples 与 Apples_c、Milk 与 Milk_t、Cars 有 8 个 …），所以撞名的货物会带上
> token 后缀（`Apples (cargo.apples_c)`），保证**两个不同的货物永远不会显示成
> 同一个名字**。

> **可选货物清单 = `CargoCatalogue.SelectableTokens`（431 项）**：游戏数据表 ∪
> 费率表 ∪ 存档实测表的并集，去掉游戏自身从不引用的 `cargo_obsole.*` 旧名。
>
> 单靠 `GameNames.Cargo`（`def.scs` / `dlc_*.scs` 的 `cargo_data` 定义表）会
> **漏掉一部分游戏实际在用的货物** —— 例如通用货运 `cargo.haulie` 就没有
> `cargo_data` 定义（游戏自己的任务里引用了它 183 次），只能从**费率表**里拿到
> （那张表是按真实存档实测手工维护的，共 360 项；有些货物**连 `cargo_data` 里都
> 没有定义**，只能靠它兜住）。反过来也不能只拿费率表与实测表：它们缺了
> `cargo_data` 里的 DLC 货物。三张表取并集才既不缺也不多。
>
> `cargo_obsole.*` 是**游戏自身从不引用的旧名**（游戏的改名映射表
> `cargo_name_mapping` 里 73 对映射无一涉及 obsolete；存档里游戏生成的任务也
> 从不引用它们，只有历史遗留的少数几种被引用过），所以排除在外。

> ⚠️ **「不在 `cargo_data` 里」≠「游戏不用」**：本工具的可选货物清单是
> **游戏数据表 ∪ 存档实测表**，两者取并集 —— `cargo_data` 里没有的货物，
> 可能仍被游戏派发（如通用货运 `cargo.haulie`，游戏自己的任务里引用它 183 次，
> 但它没有 `cargo_data` 定义），只靠 `cargo_data` 会漏掉一整类在用货物。
> 判断一个货物还在不在用，要看**游戏自己的任务引用了它多少次**，而不是看数据文件里
> 有没有它的定义。

> ⚠️ **一条容易踩的推理错误**：在游戏数据文件里**搜不到某个 token 的定义，只能说明
> 「定义不在那儿」，推不出「游戏不用它」**。本工具、测试与产品都曾据此把
> `cargo.haulie` 当成过时 token —— 而它恰恰是游戏引用最多的通用货运货物
> （游戏自己的任务里引用了 183 次）。判断一个货物能不能用，要看**游戏自己的任务
> 引用了它多少次**，而不是看数据文件里有没有它的定义。

> **卡车型号无法显示**：游戏存档里根本没有车型字段（`vehicle` 单元只有磨损、油量、车牌等），
> 卡车的型号名只存在于 3D 模型资源中，因此工具以**车牌 + 所属车库**标识卡车。
> 挂车型号可以显示 —— 存档里的 `trailer_def` 单元带 `source_name` 字段
> （如 `trailer_def.scs.gooseneck.singl_3e_40.container`），据此可解析出
> 「Gooseneck Container」这样的可读名称。

---

## 车库复制的内部机制与识别判据

本章记录「复制到车库 / 修复车牌 / 删除副本」三个按钮背后的实现推理，供维护者参考。玩家向说明见 [README.md §车库复制功能怎么用](../README.md)。

### 识别判据分两级

「删除副本」只用**游戏自己不会产生的客观证据**作为默认删除依据，宁可漏删、绝不误删原车：

1. 自有车车牌为空（游戏从不给自有车空牌，空牌只属于经销商库存车）；
2. 车牌标记客观非法（未知标签 / 标签不配对 / 国家分隔符异常，`LicensePlateRules.IsValidLicensePlate` 判定失败）；
3. 挂车的 `trailer_def` 是克隆出来的（与另一辆更早的挂车同 `source_name` 但 def 单元不同 —— 游戏每个车型只登记一个 def）。

另有两条**低置信**信号，只在确认框里单独列出、需用户二次确认，默认绝不删除：

- 卡车的 `profit_log` 带工具指纹（`history_age: 0` 且统计条目为空，并存在配置相同的另一辆车）；
- 车牌合法、但模板与同族多数不同（如 `right=148` vs `right=149`）。

游戏允许玩家拥有多辆**配置完全相同**的车（实测最多 9 辆一组），同款车的车牌末位偶然只差一个字符的概率也不低（末位是字母时约 1/26）。所以「配置相同」「车牌差一字符」「合法车牌模板不同」都**不能**单独作为删除依据。预览里可证明项与低置信项分开列出：**默认删除数 = 可证明项数**。

### 先修后删也能清干净

修复会把副本的车牌改回合法车牌，使其失去「空牌 / 非法标记」这两类车牌证据。为了让两种顺序结果一致，工具在**本地**（不写入存档）记了一份副本清单（`%APPDATA%\Ets2SaveEditor\copy-ledger.json`，按存档所在槽位索引）：复制时登记新副本，修复时登记被认出的副本，删除时按清单删除。因此**先点「修复车牌」再点「删除副本」也能一次清干净**（同一台机器、同一份存档即可；换机器或把清单删了，就请按「先删后修」的顺序）。克隆 `trailer_def` 这条判据与车牌无关，不受修复顺序影响。

「删除副本」执行前一定会列出数量并要求确认，请先备份存档。

复制功能的几条硬性规则（与社区权威实现 `truck-save-editor` 一致）：

- **不复制没有车牌的经销商库存车**（游戏解析空车牌会失败）。
- **挂车定义（`trailer_def`）是共享的**：同型号挂车共用同一个定义，游戏按「每种型号登记一次」，复制不会新增定义条目。
- **挂车数量必须小于该车库的车位槽数**，超出会被拦下并提示。
- **车牌只改可见文字**：HTML 占位车牌（未上牌的车）里的 `<align>` / `<font>` / `<img>` 标签与 `|国家码` 一个字节都不会动 —— 早期版本改坏了标签，导致游戏读档后一操作就崩。
- 复制会同步 `player.trucks` / `player.truck_profit_logs` 与 `player.trailers` / `player.trailer_utilization_logs`（一一对应、同时 +1）；**不会**动任何司机相关数组。
- **不往不可用车库写车**：权威容量映射为 `{0:0, 2:3, 3:5, 6:1}`，`status=1` 等未知车库不在其中（游戏显示「车库不可用」，写入会导致迁移闪退）。`VehicleCapacity` 对未知 status 返回 0（不再回退数组长度，避免把长度 5 的 status=1 车库误判为 5 车位）；`IsUsable`（status ∈ {2,3,6}）用于 UI 过滤，`RequireTargetUnit` 作为最后防线拒绝不可用目标。注意这只拒绝「不可证明有车位」的目标，不修改车库 status 本身 —— 历史备份里 status=1 装过车且能加载，1.62 下其权威语义尚未证实。
- **`history_age: 0` 保持不变**：权威实现（leonlarsson/Yasser5711）玩家自有车写 `nil`，但本工具以 `history_age: 0` 作为 `IsToolWrittenProfitLog` 的唯一判据，是低置信日志指纹的唯一来源；改为 `nil` 会使低置信识别失效、并在副本清单丢失后让新副本无法被识别。收益小于风险，故保留。

---

## 保存格式与格式标记的技术细节

本工具保存时一律把存档写回明文 `SiiNunit`，不保留原格式、不重新加密、不重算 HMAC。明文改值能被游戏读到是**社区长期实测的经验性兼容**（SCS 论坛 2024-05-20 主 `game.sii` 明文改值生效实测），并非 SCS 官方既定行为，且**须游戏已完全重启、该存档未被本次会话缓存读过**才能让修改生效（见 [README.md §让修改生效](../README.md)）。原加密 `ScsC` 存档在覆盖前会被自动备份为同目录的 `game.sii.bak.<时间戳>`。

工具栏上存档路径旁的**格式标记**会在你点保存之前就告诉你当前存档格式：加密档显示「加密 ScsC（保存后转明文 SII）」，明文显示「明文 SII」；鼠标悬停可看到完整说明。该标记由保存前探测到的源格式决定，仅作提示，不影响游戏行为。

---

## 路线图（P2 后续工作）

- [ ] **3NK 格式**解析（ATS 变体；`BSII` 二进制格式已于 v0.0.5 支持）
- [ ] 卡车 / 挂车**颜色与涂装**的编辑与分享
- [ ] **卡车位置 / GPS 路径 / 编队控制包**的分享
- [ ] **Mod 扫描**（加载 Mod 提供的城市 / 货物数据）
- [ ] 跨平台支持探索（Avalonia / MAUI 替代 WPF）
