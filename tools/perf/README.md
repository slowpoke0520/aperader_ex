# Windows 主窗口性能诊断

## 复测方法

在 Windows x64 交互桌面安装 Git 和 .NET 8 SDK，用包含提交历史的仓库，在根目录打开 64 位 PowerShell 5.1 或更新版本。下面的命令导出两个独立副本，编译 Release 并运行真实 WPF 窗口。无需启动游戏。测试使用临时目录、12 对 12 合成阵容和离线统计提供器。它会保存测试窗口截图和原始采样，结果写到全新的目录。

```powershell
.\tools\perf\Measure-Dev28.ps1 -CompareDesktop -Iterations 20 -Repeat 2 -TimerTicks 31 -OutDir .\artifacts\perf-ab
.\tools\perf\Compare-Dev28.ps1 -Results .\artifacts\perf-ab -FailOnRegression
```

第一条命令会自动生成对照表。第二条可单独复算，必要检查或性能目标失败时返回错误，标为 review 的项目保留给人工复核。再次采集时请换一个输出目录。若只需测原版 dev.28，可省略 `-CompareDesktop`，固定基线为 [41c5670](https://github.com/slowpoke0520/aperader_ex/tree/41c56706beb0883d3e77fd4afbf9bd50d551307b)。也可通过 `-Patch` 指定针对该原版的独立补丁。只执行自己信任的补丁。

已有雷达在运行时，仅监测实际窗口可以用下面的命令。此操作无需 SDK。若开了多份，用 `-ProcessId` 指定目标。

```powershell
.\tools\perf\Watch-ApeRadar.ps1 -Seconds 90
```

该脚本定时发送空消息，记录成功探测的 p95、超时或失败次数、进程 CPU 和内存。关闭、最小化、外部负载均可能影响结果。报告问题时请记录触发动作与时间，先检查日志和截图中的隐私信息。

## 调用路径与测量范围

- [主窗口](../../ApeRadar_EX/ApeRadar_Src/ApeRadar/MainWindow.xaml.cs)的 `Timer_Tick` 每秒检查一次战局文件。新文件进入 `ReadPlayersListAndGetDataFromServer`，先通过 `ApplyRosterMetadata` 显示基本阵容，再用完整统计调用 `ApplyBattlefieldToUI`。手动刷新可重读原文件。重试或缓存更新可能再次应用数据。时钟累计 30 次还会触发会话汇总。
- [目录扫描](../../ApeRadar_EX/ApeRadar_Src/ApeRadar/Utils/FileUtils.cs)移到后台，保留手动刷新和过期结果检查。每版实测 62 次空目录时钟触发、2 次会话汇总、0 次加载。临时战局文件的自动发现、未变化检查和手动刷新分别产生 2、0、2 次阵容应用。
- 初始化、已有战局时切换语言、保存设置等可进入 `RefreshDataGridColumns`。旧版在列组合变化时重建，单独镜像时调整顺序和玩家模板。保留两次延后执行的 `UpdateLayout`，优化前旧版重复列测试里两次合计 p95 约 0.0074 毫秒。正常换队和调整尺寸没有触发列重建。
- `MainWindow_SizeChanged` 调用主窗口的 `UpdateResponsiveLayout`。新版 [DashboardMainView](../../ApeRadar_EX/ApeRadar_Src/ApeRadar/Controls/DashboardMainView.xaml.cs) 的 `Root_SizeChanged` 也有自己的布局方法。标签宽度改在本地化更新时测量。两种界面的实际控件均检查行列虚拟化。窗口尺寸写入测试无法直接衡量真人拖动时的帧率。

## 实测与验收

下表来自打包前的桌面版源码对照。优化前后的程序内容分别对应 [58c3b5f](https://github.com/slowpoke0520/aperader_ex/tree/58c3b5fbf10772e4b42cf16dc667619bdfb35555) 和 [7605cc4](https://github.com/slowpoke0520/aperader_ex/commit/7605cc47e34215e2d97875985023c4701f7e7e0b)。两边都有常遇玩家、名单和历史界面改动，隔离了本次性能补丁。测量时使用源码快照，Git 复测从这两个提交导出。后续发布版本号和船表更新不在这组对照中。

Windows 11 x64、.NET SDK 8.0.424、运行时 8.0.30、96 DPI、简体中文。按原版→优化版和优化版→原版两轮运行，每轮预热 4 次，正式采集 20 次。表中单位为毫秒，p50 为中位数，p95 取排序后的第 95 百分位。输入等待测量排入 UI 队列的任务何时执行，到空闲还包括后续布局和绑定。没有测量在线取数、真实按键延迟或游戏帧率。

| 操作 | 到空闲 p50，原 → 新 | 输入等待 p95，原 → 新 |
|---|---:|---:|
| 新版换队 | 758.3 → 319.8 | 1079.3 → 482.8 |
| 旧版换队 | 939.7 → 198.1 | 1207.1 → 283.0 |
| 旧版重复刷新相同列 | 1228.5 → 0.398 | 1762.6 → 0.298 |
| 512 个空子目录 | 43.4 → 39.9 | 57.3 → 0.167 |
| 新版宽高调整 | 89.1 → 87.4 | 269.0 → 364.3 |
| 旧版宽高调整 | 178.6 → 238.1 | 465.8 → 512.3 |

换队时两种界面的行卸载通知各从 960 降为 0。旧版重复刷新相同列为直接调用的压力测试，40 次列集合变更通知从 560 降为 0。两种界面换队时的同步返回中位耗时均增加，优化后各 40 次输入等待仍全部超过 50 毫秒。这些结果不能确定某次实战卡顿的原因。

- 必要检查涵盖虚拟化、临时战局流程、列变化、扫描线程和调用次数。129 项通过。
- 9 个界面更新场景要求到空闲耗时与 UI 线程分配量中位数各降低至少 20%，5 个轮询场景要求输入等待 p95 不超过 5 毫秒。23 项目标通过。
- 每轮比较 5 对截图。两种界面的尺寸调整输入等待 p95 以原值 × 1.10 + 5 毫秒为复核线。12 项中 11 项通过。新版宽高调整超线，追加的逐尺寸交替测量中 p95 为 326.3 → 200.9 毫秒，仅改宽度则为 137.0 → 149.0 毫秒。保留原始预警，未确认拖动性能改善。

[分场景汇总](results/comparison.csv) · [方法调用](results/all-paths.csv) · [验收结果](results/checks.csv) · [独立的逐尺寸复测](results/paired-comparison.csv)

复测脚本默认执行常规对照。最后一份逐尺寸结果来自额外实验，按每个动作 80 对同尺寸样本、交替先后顺序运行，不包含在默认脚本中。
