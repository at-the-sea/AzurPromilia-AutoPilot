# APN · 新芽工作台 0.1.0

这是独立的 Windows x64 本地开发预览，不是实机验证过的无人值守发行版。首条工作流为 **绑定窗口 → 标定页面和地图 → 编辑路线 → 实测巡航 → 记录断点**。没有复制 APAP 代码、账号、游戏资源、模型、地图或私人路线。没有内置虚构的“已校准”数据。

## 直接运行

将 ZIP 完整解压到一个新目录，双击 **APN.exe**。不要求管理员权限，不改系统 PATH。包含 .NET 10 x64 运行时，需要 Microsoft Edge WebView2 Runtime；OpenCV、ONNX 等原生组件可能需要 Microsoft Visual C++ x64 运行库。仅在有权操作且允许自动化的环境中使用。

- 首次启动不采集游戏画面。自动查找 AzurPromilia / AzurPromiliaJP 候选窗口，在「地图与任务」手动选择一个窗口。之后按已选进程名恢复绑定，不自动启动任务。选“未绑定”清除偏好。
- **F10 全局急停**。看顶部是否成功注册；若被占用，改用原生「停止」按钮。暂停和停止不依赖地图。输入默认前台，开始后切回目标窗口。设置可按动作选兼容消息，兼容模式可以在背景继续派发。若顶部提示抬键未确认、输入被隔离，请手动检查游戏键鼠状态。可再次按 F10 补放；退出也会再尝试，但都不会重新启用派发。重启 APN 前先确认没有残留持键。不要在实机验证之前离开电脑。
- 选择「画面标定」导入有权使用的新芽山谷北向 PNG，填写地图版本、米/像素。有效地图单位是米，X 向东、Y 向北，图像左上角初始为 (0,0)。小地图请锁定北向，地图资源需与游戏当前版本一致。「画面标定」会显示缺少的底图及主要标定。
- 打开目标画面，选择「截取当前帧」，在**有效内容区**拖选独特、稳定的特征，再「保存选区」。只写入选中模板，不把整帧保存到磁盘。各键说明见下。地图、模板、设置修改后重新启动任务生效。
- 回「地图与任务」，点击添加航点，按顺序设置通过、停靠、交互和围栏。使用「确认走廊」明确标注可通行的地面线段；航点之间不自动相连。没有已确认走廊或地图道路网时不行进。底图、路线版本和点位必须一致。地图预览和执行均使用同一后端 Ground 规划。仅能接入同层已确认走廊，线路端点允许在不穿围栏时接上 1.5 米内的走廊边缘。识别到偏出当前段时先停步重规划；无安全接回段则记未抵达。虚线缺口不作为可通行连接。起降和空中段仅预留，当前跳过并记录。
- 「另存」写入个人副本。「导入」接受 JSON 和已导出的路线 ZIP。「导出」导出下拉列表中选中的已保存版本；未另存的改动不包含在内。「启动任务」使用当前编辑的路线快照，运行中编辑不会更改正在执行的任务。按完整路线摘要匹配进度，重启从实测画面重新定位。
- 工坊支持离线 ZIP、扁平文件夹和用户指定的 HTTPS 静态索引。先核对来源，安装后点「启用 / 导入路线」。下载与导入只安装，点启用才切换。只能选一个下次任务使用的资源标定，导入纯路线不会切换标定。更新另存版本，旧版本可重新校验后切换。取消订阅不删除历史版本和个人副本。同版本重新订阅时，若校验确认内容一致，只恢复订阅状态；不一致不会覆盖现有文件。只有已安装内容可离线使用。
- 「设置与诊断」可导出最近 80 条内存状态和运行参数。开发者工具与画面附件默认关闭，分享前自行检查导出的 ZIP。

## 标定键与配置

使用 %LOCALAPPDATA%\APN\personal\calibration。底图名为 map.png，版式为 profile.json，个人路线在同级 routes 中。设置存放于 %LOCALAPPDATA%\APN\settings.json；工坊版本在 workshop 中，SQLite 历史和断点在 records\activity.db。内置页面和入口在程序目录 builtin\pages.json。请先退出再手动编辑。

| 标定键 | 含义 |
|---|---|
| hud / menu / zone / bigMap / detail / daily | 世界、菜单、新芽区域图、世界地图、传送详情、奖励页的独立稳定特征。hud 不应同时出现在地图上。 |
| risk / loading / combat / reconnect / popup / settlement | 高危确认、过渡、明确战斗、重连、普通阻挡、结算。不要把小地图消失当战斗。 |
| mapIcon / openMap / openDaily / dailyShortcut / sprout / worldMap | 可见入口；地图快捷键默认 M，返回默认 Esc。 |
| close / safeBlank / acceptReward / reconnectFree | 仅采集无消费风险且语义确定的按钮或安全区域。不要把通用确认、付费按钮设为这些特征。 |
| bigRegion / miniMap | 大地图中无遮挡的交互区、小地图正方形区域。两者是区域坐标，不生成模板。 |
| player / center / miniCenter | 大地图玩家标志、居中按钮、小地图中心（可选，动态纠偏）。player 应单独选取，不以传送按钮代替。 |
| heading / camera | 小地图上的角色、镜头朝向指针尖端。检测位置相对小地图中心计算朝向。旋转图案不稳定时改用颜色规则。 |
| dailyClaim / dailyClaimed / dailyDisabled | 免费日常奖励按钮、已领取、不可领取，后三者分别识别，排除状态优先。邮件类用 mail 前缀，仅适用于同一奖励页可见对象。 |
| marker-ID / anchor-ID / teleportFree | 对应锚点图标、详情独有标记、明确免费的传送按钮。前两项需手动配置。锚点未配置时不执行传送。 |
| interactFree / interactionDone | 无资源消耗的交互和完成证据，未确认时不计为完成。 |

profile.json 的 map 包含 version、origin、metersPerPixel、bigMap、miniMap、miniScale、roads 和 anchors。miniScale 为底图像素 / 小地图客户区像素；默认 1 要根据实际缩放校准。道路格式为 {"a":{"x":0,"y":0},"b":{"x":20,"y":0},"layer":0,"cost":1}，以相同端点建立连接。锚点格式为 {"id":"A","marker":{"x":0,"y":0},"landing":{"x":2,"y":0},"layer":0}，marker 只表示图标，landing 用于挑选邻近锚点，最终位置仍要重新配准。

features 下每个键对应一条规则。area 使用有效内容区比例 x/y/width/height。模板规则由工作台生成；颜色规则还需 color（例如 #31C697）、tolerance、threshold（范围内命中比例）。OCR 可选，使用 text 和 exclude，例如 "text":"领取","exclude":["已领取","不可领取"]。自备合法本地 ocr.onnx 和 alphabet.txt（每行一字，0 为空白），输入 NCHW BGR 浮点 [-1,1]、输出 [1,T,C] CTC。工坊禁止携带模型或脚本。

最低巡航材料为可用的地图、hud、zone、player、miniMap、bigRegion、朝向特征和正确比例。补充所在页面、弹窗、战斗等特征才能处理这些情形。没有真实标定时只能用于编辑和检查，不能据此认定可巡航。

## 工坊协议

ZIP 根目录为 manifest.json 和扁平文件，以 SHA-256 十六进制校验。支持 route、profile、bundle。配置文件只允许 route.json / profile.json，图像只允许 PNG。宿主兼容号 0.1。示例清单结构：

    {"id":"my-route","version":"1.0.0","author":"本地","kind":"route","game":"AzurPromilia","host":"0.1","map":"sprout","files":{"route.json":"<文件 SHA-256>"}}

HTTPS 索引为 JSON 数组，每项包含 id、version、author、kind、url（包的绝对 HTTPS 地址）、sha256（整个 ZIP 的 SHA-256）。不内置远程来源，不执行包内代码。摘要只能核对一致性，不能替代信任来源。来自陌生来源的图像和规则可能导致误触，启用前人工核对。

## 从源码构建

Windows x64、Node 24、npm 11、PowerShell 7。锁定 SDK 10.0.405，已有 SDK 可跳过引导。开发 SDK 位于用户目录 .apn-sdk，不做系统安装。

    pwsh -File .\tools\bootstrap.ps1
    pwsh -File .\tools\build.ps1 -Package -Check
    pwsh -File .\tools\verify.ps1 -Archive .\artifacts\<时间>\APN-0.1.0-win-x64.zip

构建执行 npm ci、TypeScript 严格检查、Vite、NuGet 锁定还原、Release 编译和 tests/Logic 纯算法检查。缓存齐全时可加 -Offline 禁止 npm 联网。-Check 运行真实 APN.exe --check，以独立临时数据目录初始化页面图、SQLite、SIFT 和隐藏 WebView2，等待实际 React / Leaflet 首屏握手后退出。自检不枚举游戏窗口、不注册热键、不生成假帧、不派发输入，也不验证识别效果。

## 当前限制与验收

未用真实游戏画面或控制进行端到端验证。WGC/DXGI 的驱动差异、遮挡/黑屏、DPI、输入失焦与释放时延、转向灵敏度、地图配准误差、传送/战斗/领奖、长期稳定性和工坊外部更新均待使用者在授权环境验证。PrintWindow 为同步兼容接口，目标应用阻塞时可能延迟；F10 和持键超时不依赖采集线程。窗口消失时保留队列及下一目标；同一已选游戏进程名重新出现并收到画面后自动接回，不覆盖手动暂停或急停。不自动拉起游戏。紧急停止不能替代主动关闭游戏。暂未提供自动战斗、三维寻路或客户端重启、公共内容索引和外部分发授权。详见源码内 ACCEPTANCE.md。
