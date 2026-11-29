# 液体模拟优化 / Liquid Simulation Optimization

《Probably Stolen》模组 v0.4.1。每次过夜先完整执行第一轮原版逐秒模拟，再根据液体成分、温度和存放位置，将已稳定的容器移出后续轮次。仍在升温、降温或反应的容器继续模拟。[Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3848038964)

## 安装与兼容性

在 Steam 订阅后，到游戏主菜单的改装件菜单启用模组并重启。优化默认开启，可在该模组设置的「过夜实验」中关闭「首轮后跳过稳定液体」。每晚的阶段耗时可在 F8 控制台或 `Player.log` 中查看。F8 控制台需要在游戏安装目录启用 `dev.txt`。

已在正式版 `100-Rev13`（Steam Build `26525552`）验证。当游戏版本未核对，或当晚出现未核对的逐秒回调（例如冰箱）时，当晚沿用完整的原版模拟。

## 实测

以下是同一份存档的对照结果。实际收益取决于库存和启用的模组。

| 阶段 | 原版逐秒模拟 | 开启优化 |
| --- | ---: | ---: |
| 整段过夜（含动画） | 5.26 秒 | 2.50 秒 |
| 逐秒模拟 | 3.63 秒 | 0.88 秒 |

## 构建与本地安装

在仓库根目录构建 `OvernightTiming.csproj`，已用 .NET SDK 8 验证，目标框架为 `netstandard2.1`。项目使用游戏安装目录中的 `Assembly-CSharp.dll`、`0Harmony.dll` 和 `UnityEngine.CoreModule.dll`。

```powershell
$gameDir = 'D:\Steam\steamapps\common\Probably Stolen'
dotnet build .\OvernightTiming.csproj -c Release "-p:GameDir=$gameDir"
```

也可以设置环境变量 `PROBABLY_STOLEN_GAME_DIR` 后直接构建，或通过 `-p:GameManaged` 指向现有的 `Probably Stolen_Data/Managed` 目录。

在游戏安装目录创建 `Mods/seacolour_overnight_timing/`，将以下文件复制到该目录，然后在游戏的改装件菜单启用并重启。同一模组 ID 同时存在本地和工坊版本时，游戏优先加载本地版本。

- `bin/Release/netstandard2.1/OvernightTiming.dll`
- `manifest.xml`
- `preview.png`

## English

Liquid Simulation Optimization runs the first overnight tick in full and skips the remaining ticks for containers verified to be stable. The optimization is on by default. Turn it off under **过夜实验 → 首轮后跳过稳定液体** (Overnight Experiments → Skip Stable Liquids After the First Tick). Untested game versions or an unreviewed tick callback, such as a fridge's, keep the full vanilla simulation for that night. [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3848038964)

Version 0.4.1 was tested on the public `100-Rev13` release (Steam Build `26525552`). On the same save, the overnight transition took 2.50 s with the optimization and 5.26 s with vanilla ticks. The per-second simulation took 0.88 s and 3.63 s, respectively. Results vary with inventory and enabled mods.

Build the root `OvernightTiming.csproj` with .NET SDK 8 using the command above. Set `GameDir` or `PROBABLY_STOLEN_GAME_DIR` to the game installation, or `GameManaged` to its managed assembly directory. For a manual installation, copy the built DLL, `manifest.xml`, and `preview.png` to the game's `Mods/seacolour_overnight_timing/` folder.

## 许可证 / License

[MIT](LICENSE)
