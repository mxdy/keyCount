# keyCount — BrimDeck 按键统计插件

给 [BrimDeck](https://github.com/MoFeng2223/BrimDeck) 写的原生插件：在灵动岛（刘海 / 胶囊）收起行弹出你刚按下的键并渐隐，展开面板可看每个按键的次数与总次数。

> 插件系统目前只在 BrimDeck 的 `feat/plugins` 实验分支（契约 1.12），正式版 1.4.x 没有插件管理入口。需要自行构建该分支的宿主（加 `-p:SkipInputMethodNative=true` 可跳过 C++ 输入法适配），或等它合入正式版。

![面板](screenshots/page-dark.png)

## 需要的 BrimDeck 版本

- **插件系统目前只在 BrimDeck 的 `feat/plugins` 分支**，尚未合入 main / release 正式分支。已验证的宿主构建为 commit `89d09184`（2026-12-11），其应用版本信息显示为 **1.4.0-alpha.2**（`ProductVersion: 1.4.0-alpha.2+89d091848711479092656e9882502a112471d47c`），提供的插件契约为 **1.12**。
- 本仓库 `module.json` 声明 `apiVersion: 1, apiMinor: 12`，宿主契约 minor 低于 12 的构建会拒绝加载；插件只使用公开契约，不引用宿主内部程序集，所以不需要钉死宿主小版本。未来 `feat/plugins` 若提升契约或改动成员，需要重新构建并更新 `dist/keycount`。
- **正式版 1.4.0 / 1.4.1 / 1.4.2 等 1.4.x（main / release 分支）没有插件管理入口，无法安装本插件**。等插件系统合入正式版后，只要正式版宿主的应用版本/插件契约不低于 1.12 且提供清单声明的能力（`ui.pages`、`ui.compact-parts`、`ui.widgets`、`ui.settings`、`ui.presentation`、`storage.data`）即可使用。
- 宿主是 .NET 10（Windows Desktop）应用；自行构建 `feat/plugins` 宿主需要 .NET 10 SDK，加 `-p:SkipInputMethodNative=true` 可在没有 Visual Studio C++ 工具链的机器上跳过输入法原生适配。安装 `dist/keycount` 时宿主需已安装 .NET 10 Desktop 运行时。

## 功能

- **收起行瞬时弹出**：按下任意键时，蓝底键帽（显示该键，如 `A`、`空格`、`退格`、`←`）和今日总次数一起从岛旁弹出——键帽 0.62→1 缩放弹出约 190 ms，数字用 `RollingDigitsView` 正常滚动，停留约 540 ms 后再用 400 ms 渐隐到透明；最后一次按键约 1 秒后部件整体撤下，岛宽自动缩回，不留空位。正常敲击只有这套安静的变化，不抖动、不出特效。动画遵循宿主「关闭动画」设置（关闭时无缩放/渐隐/特效，只显示约 1 秒）。
  - 今日次数显示字号 20 DIP（四位数宽度内不缩字），读数整体约 105 DIP 宽。
  - **连击分级**（相邻按键间隔 ≤200 ms 记入连击，超过即断连回到正常状态）：
    - **正常敲击（连击 < 10）**：安静弹出 + 渐隐。
    - **快打（10 连击起）**：每次按键只在滚动数字的最右一位（个位，也就是最后跳动的那一位）周围冒出 9 道尖锐的锥形火星流光（按数字位数与 Viewbox 缩放实时计算该位位置；白热头部 + 橙色拖尾，约 180–300 ms 近距离滑出并渐隐），同时从该位附近冒出 3 团半透明烟雾（缓慢膨胀上飘约 420–640 ms 后消散，带少量错峰延迟）。
    - **超快打（20 连击起）**：在快打火星基础上，读数行做约 240 ms、±4 DIP 的衰减抖动，并生成 4–5 道不规则锯齿状蓝白闪电（带随机分叉与外发光，起点/终点随机散布在读数周围的椭圆云内、方向随机，短击、斜穿键帽和数字都有，闪烁约 150–260 ms，超快打时每两次按键触发一次闪电，避免叠加过密）；闪电都留在读数框内并留出边距，避免被宿主的视图裁剪成规整矩形，密集时呈杂乱的电场轮廓。
  - 模组只能在自己的读数区域内做缩放、抖动、火星和闪电：灵动岛外壳的形状与位置由宿主管理，没有向模组开放「抖动整个岛」的接口，实际观感是岛因读数出现而临时增宽 + 读数区域抖动/闪电 + 火星飞出。
- **面板**：顶部为今日总次数（滚动数字）、累计次数、今日出现的按键种类数；下方是按次数降序排列的键帽网格（可滚动），每格显示键名与当日次数。面板打开期间排序保持稳定，重新打开才重排；无按键时显示空状态提示。
  - **重置**：面板右上角有「重置」按钮，点一下变为「再点清零」，3 秒内再点一次即清空今日分键计数与累计次数并立即写盘；不点则 3 秒后自动恢复。
  - **自动重置按自然日**：本地日期变化后（零点后的第一次按键或每 5 秒的定时检查）自动清空当天的分键计数，`AllTime` 累计保留。
- **组件与设置**：组件开关「按键统计」控制面板与整体启用；设置项「在灵动岛显示最近按键」（默认开启）只控制收起行读数。
- **计数细节**：全局低级键盘钩子（`WH_KEYBOARD_LL`，独立消息泵线程，不阻塞 UI）；只保留当天每个按键的次数与全时累计总数，跨天（本地自然日）自动清空当日计数；按键名以中性名存储（`A`、`Space`、`Enter`、`Backspace`…），按当前语言显示短名。

![收起行按键弹出](screenshots/host-key-pop.png)

![快打 10 连击时的火星流光](screenshots/host-key-fast.png)

![超快打 20 连击时的闪电与抖动](screenshots/host-key-super.png)

## 安装

1. 宿主需为含插件系统的 BrimDeck（`feat/plugins` 分支）。
2. 打开 **设置 → 插件 → 插件管理**，开启「插件系统」。
3. 点「安装插件」，选择本仓库的 `dist/keycount` 文件夹（里面直接含 `module.json`）；或手动把 `dist/keycount` 整个文件夹复制到 `%LOCALAPPDATA%\BrimDeck\mods\keycount`。
4. 刷新并手动启用「按键统计 / Key Count」，首次启用需在确认框中点「信任并启用」。
5. 在 **设置 → 收起外观 → 收起样式** 选择「刘海」或「胶囊」（「指示条」样式按宿主规则不显示任何模组读数）。
6. 插件详情里的设置项 **「在灵动岛显示最近按键」** 保持开启，收起后按键即可看到弹出效果；插件详情里的「打开：按键统计」或展开岛后的页面菜单可打开面板。

`dist/keycount` 即构建产物（`module.json` + `BrimDeck.KeyCount.dll` + `BrimDeck.KeyCount.deps.json`），也可用 GitHub 的 Code → Download ZIP 下载后取其中该目录。

## 从源码构建

需要 Windows、.NET 10 SDK、PowerShell 7+，以及一份从 BrimDeck `feat/plugins` 导出的模组 SDK：

```powershell
git clone -b feat/plugins https://github.com/MoFeng2223/BrimDeck
cd BrimDeck
pwsh ./build/ExportModuleSdk.ps1 -OutputDirectory D:/BrimDeck-sdk -ArtifactsDirectory D:/BrimDeck-sdk-build
```

然后在本仓库根目录：

```powershell
pwsh ./build.ps1 -Sdk D:/BrimDeck-sdk
```

脚本会把 `package/keycount` 复制到 `dist/keycount/`。等价的手动命令：

```powershell
dotnet msbuild BrimDeck.KeyCount.csproj -restore -t:GetModulePackage -p:Configuration=Release `
  -p:BrimDeckSdk=D:/BrimDeck-sdk -p:ArtifactsPath=.build -nologo
```

静态检查（BrimDeck SDK 自带检查器）：

```powershell
dotnet D:/BrimDeck-sdk/tools/checker/BrimDeck.ModuleCheck.dll dist/keycount
```

默认检查通过；会报告两条预期的 `native-import` 警告（`user32.dll`、`kernel32.dll`，键盘钩子必需），`--warnings-as-errors` 因此会失败。

## 数据

业务数据位于 `%LOCALAPPDATA%\BrimDeck\modules-data\keycount\`，不联网、无权限声明：

- `stats.json`：`{ Day, Counts:[{Key,Count}], AllTime }`。只保存当天的每个按键次数，`AllTime` 为累计总次数。每次按键先在内存累加，每 5 秒、休眠及停用/退出时写盘；写失败计入模组诊断并在下次重试。
- `preferences.json`：`{ Enabled, Compact }`。

存储缺失时用默认值；JSON 损坏或版本不受支持时插件拒绝启动并保留原文件，不自动覆盖。

## 已知限制

- 只在插件启用且宿主运行期间计数；退出 BrimDeck 后的按键不计，不保存更早一天的分键历史（累计总数保留）。
- 全局低级键盘钩子看不到以更高完整性级别运行的窗口（如管理员权限程序）里的按键，除非宿主以管理员运行。
- 按住不放产生的自动重复以及自动化工具注入的按键各算一次。
- 收起行读数宽度固定约 105 DIP（缩放后为 105×scale），一次只显示最近按下的一个键；出现期间岛临时增宽，隐藏后恢复。
- 抖动、火星与闪电只作用于读数区域；整个灵动岛外壳的抖动需要宿主提供能力，模组无法驱动。
- 「指示条」收起样式下宿主隐藏所有模组读数，只有「刘海」/「胶囊」可见。
- 与宿主同进程运行、无沙箱；钩子启动失败时面板会提示「键盘监听未能启动」并在模组诊断记录 Win32 错误码。
- 已在 BrimDeck `feat/plugins` 本地构建宿主（`-p:SkipInputMethodNative=true`）中验证：插件启用、错误次数 0、真实键盘输入计数并写盘、面板页显示、刘海收起行按 F24/A/B 弹出键帽与次数并在约 1 秒后撤下。主题切换、多显示器与通知覆盖尚未在实机逐项确认。

## 许可

[MIT](LICENSE)
