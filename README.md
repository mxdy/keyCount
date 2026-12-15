# 按键统计 / Key Count

BrimDeck 原生模组：统计每个按键的敲击次数，在灵动岛收起行弹出最近按下的键，并在面板里查看每个按键的次数与总数。

- 版本 1.0.0，模组 ID `keycount`，依赖宿主契约 1.12（BrimDeck `feat/plugins` 分支，.NET 10 / WPF）。
- 无第三方依赖，无网络访问，无权限声明。

## 功能

- **收起行瞬时弹出**：按下任意键时，蓝底键帽（显示该键，如 `A`、`空格`、`退格`、`←`）和今日总次数一起从岛旁弹出——键帽 0.62→1 缩放弹出约 190 ms，读数行同时做一次约 220 ms 的横向衰减抖动（约 ±3 DIP），停留约 540 ms，再用 400 ms 渐隐到透明；最后一次按键约 1 秒后部件整体撤下，岛宽自动缩回，不留空位。连续打字时部件保持在场，每次按键重新弹出、抖动并重置渐隐。动画遵循宿主「关闭动画」设置（关闭时无缩放、抖动、火星与渐隐，只显示约 1 秒）。
  - 今日次数用更大的字号显示（20 DIP，四位数宽度内不缩字；读数整体约 105 DIP 宽）。
  - **火星效果**：连续快速敲击时（连续 3 个键、相邻间隔均不超过 200 ms），每次按键从键帽飞出 7 颗金色/橙色小火星，上飘扩散并渐隐（约 340–560 ms），可以越出读数框到岛的边缘；慢速打字不触发。
  - 模组只能在自己的读数区域内做缩放、抖动和火星：灵动岛外壳的形状与位置由宿主管理，没有向模组开放「抖动整个岛」的接口，所以实际观感是岛因读数出现而临时增宽 + 读数行快速抖动 + 火星飞出。
  - 宿主只在「刘海」或「胶囊」收起样式里给模组读数留位置（「指示条」样式按宿主规则隐藏全部模组读数）。
  - 部件存在与否由 `IModuleCompactPart.Active`（最近 1 秒内有按键）驱动，模组通过 `IModulePresentation.Invalidate()` 请求宿主增删。
- **面板**：顶部显示今日总次数（滚动数字）、累计次数、今日出现的按键种类数；下方是按次数排序的键帽网格（可滚动），每个键帽显示键名和当日次数。面板打开期间排序保持稳定，重新打开才重新排序。无按键时显示空状态提示。面板页在展开态的灵动岛里打开，不受收起样式影响。
  - **重置**：面板右上角有「重置」按钮，点一下变为「再点清零」，3 秒内再点一次即清空今日分键计数与累计次数并立即写盘；不点则 3 秒后自动恢复。
  - **自动重置按自然日**：本地日期变化后（零点后的第一次按键或每 5 秒的定时检查）自动清空当天的分键计数，`AllTime` 累计保留。
- **组件与设置**：组件开关「按键统计」控制面板是否提供与整体启用；设置项「在灵动岛显示最近按键」（默认开启）只控制收起行读数。组件和设置都存放在 `preferences.json`，不随视图销毁丢失。
- 按键名称在存储中使用中性名（`A`、`Space`、`Enter`、`Backspace`…），显示时按当前语言取短名（空格 / 退格 / 回车 / ↑↓←→）。

## 构建

需要 SDK 目录（见上级目录 `brimdeck-sdk/`，由 `BrimDeck/build/ExportModuleSdk.ps1` 导出）：

```powershell
dotnet msbuild keycount/BrimDeck.KeyCount.csproj -restore -t:GetModulePackage -p:Configuration=Release `
  -p:BrimDeckSdk=C:/Users/tanji/projects/brimdeck-keycount/brimdeck-sdk `
  -p:ArtifactsPath=C:/Users/tanji/projects/brimdeck-keycount/keycount-build -nologo
```

产物在 `keycount-build/bin/BrimDeck.KeyCount/release/package/keycount/`（`module.json`、`BrimDeck.KeyCount.dll`、`BrimDeck.KeyCount.deps.json`）。

静态检查：

```powershell
dotnet brimdeck-sdk/tools/checker/BrimDeck.ModuleCheck.dll keycount-build/bin/BrimDeck.KeyCount/release/package/keycount
```

默认检查通过；会出现两条 `native-import` 警告（`user32.dll`、`kernel32.dll`），因为全局键盘钩子必须 P/Invoke，`--warnings-as-errors` 会因此失败，属预期。

## 安装

1. 宿主需运行含模组系统的 BrimDeck（`feat/plugins` 分支自行构建，或等其合入正式版）；正式版 1.4.2 不带模组管理。
2. 在 BrimDeck「设置 → 工具 → 模组」开启模组系统并「打开模组文件夹」。
3. 把整个 `package/keycount` 目录复制到该 `mods/` 目录，得到 `mods/keycount/module.json`。
4. 刷新并手动启用「按键统计」（外来模组默认关闭）。
5. 展开灵动岛 → 页面菜单选「按键统计」；收起行的读数由模组开关和「收起外观」顺序控制。

## 数据

`IModuleStorage`，位于应用数据目录 `modules-data/keycount/`：

- `stats.json`：`{ Day, Counts:[{Key,Count}], AllTime }`。只保留当天每个按键的次数，跨天（本地时间零点后的第一次按键或定时检查）清空当日计数，`AllTime` 累计保留。
- `preferences.json`：`{ Enabled, Compact }`。

每次按键先在内存累加，每 5 秒、休眠和停用/退出时写盘一次，写失败记入模组诊断并在下次重试。读取时缺失用默认值；JSON 损坏或不受支持时模组拒绝启动，**不覆盖原文件**。

## 已知限制

- 只管本模组启用、宿主进程运行期间的按键；退出 BrimDeck 后的敲击不计，也不保存更早一天的历史。
- 全局低级键盘钩子看不到更高完整性级别窗口（例如以管理员身份运行的程序）里的按键，除非宿主本身以管理员运行。
- 按住不放产生的自动重复、以及自动化工具注入的按键都会各算一次「按下的键」。
- 键盘钩子运行在独立消息泵线程，不阻塞 UI 线程；但任何模组都与宿主同进程、无沙箱，钩子失败时面板会显示「键盘监听未能启动」并在模组诊断记录 Win32 错误码。
- 收起行读数宽度固定约 105 DIP（缩放后为 105×scale），一次只显示最近按下的一个键；出现期间岛临时增宽，隐藏后恢复。
- 抖动/火星只作用于读数区域；整个灵动岛外壳的抖动需要宿主提供能力，模组无法驱动。
- 已在真实宿主中验收（本地构建的 `feat/plugins`，`-p:SkipInputMethodNative=true`）：插件管理识别并启用「按键统计」，状态「运行中」，模块详情错误次数 0；真实键盘输入被钩子计数并写入 `modules-data/keycount/stats.json`；岛内面板页正常显示；刘海样式收起行在按键时弹出键帽与今日次数、约 1 秒后渐隐撤下（见 `shots/host-key-pop.png`）。主题变化、多显示器与通知覆盖仍待实机确认。
