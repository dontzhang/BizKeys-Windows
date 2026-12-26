# 各品牌商务本“协作键”事件号收录表

> 用法：在你自己机器上运行 `BizKeys.exe --learn`（或托盘右键“识别按键”），依次按一下那些原本没用的键，
> 把窗口里给出的配置行抄到这里，并提 PR。格式：`机型 | 键面图标/位置 | 按下后系统收到的信号 | 配置写法`

## HP（惠普）

### HP EliteBook 735 G5（实测：BIOS Q81 Ver.01.29.00，Windows 10 LTSC，2026-12）

键盘右上角 F12 及其右侧 3 个键，都是 EC 直接发出的“**不存在的功能键**”模拟组合（Ctrl+Alt+F13 之类），
走的是普通扫描码通道，由惠普 HP Hotkey Support（QLBController + KeyboardHook.dll）拦截后去调 Skype for Business。

| 键位 | 键面图标 | 按下后系统收到 | 配置写法 |
|---|---|---|---|
| F12 | 日历（小格子） | `Ctrl + Alt + F13`（扫描码 0x64） | `scan:0x64` |
| F12 右边第 1 个 | 显示器（共享屏幕 Share/Present） | `Ctrl + Alt + F22`（扫描码 0x6D） | `scan:0x6D` |
| F12 右边第 2 个 | 电话听筒（接听 Call Answer） | `Alt + F15`，随后紧跟一个左 Win 键（扫描码 0x66） | `scan:0x66` |
| F12 右边第 3 个 | 带箭头听筒（挂断 Call End） | `Ctrl + Alt + F14`（扫描码 0x65） | `scan:0x65` |

> 注：物理键盘上并没有 F13~F22 这些键，所以 `scan:0x64/0x65/0x66/0x6D` 不会和正常打字冲突。
> BizKeys 会吃掉触发键本身以及紧随其后的 Win 键（防止弹出开始菜单），所以不用额外处理。

### 走 HP BIOS WMI 事件（`hpqBEvnt`）的机型

部分惠普机型（如 OMEN 的 OMEN 键，以及一些走 BIOS 硬件事件的机型）不是扫描码而是 WMI 事件：

| 机型 | 键位 | 事件写法 | 参考 |
|---|---|---|---|
| HP OMEN 系列 | OMEN 键 | `hpwmi:0x1D:0x21A5`（EventID=29, EventData=8613） | 来自 OmenMon 项目公开的查询语句 `SELECT * FROM hpqBEvnt WHERE eventData = 8613 AND eventId = 29` |
| （待补充） | | | |

## Dell / Lenovo / 其他品牌

欢迎补充。部分机型的“电话 / 日历”键会以普通扫描码（`scan:0x..`）出现；另一些会走厂商自己的 WMI / ACPI 事件。
用“学习模式”窗口看那一行是 `KEY scan=0x..` 还是 `HP-WMI EventID=..` 就一目了然。

## 如何采集（30 秒）

1. 运行 `BizKeys.exe --learn`，弹出“按键识别（学习模式）”窗口；
2. 依次按一下那些没反应的键（每按一次窗口里就多一行）；
3. 点“复制该行配置写法”，粘贴到你的 `BizKeys.ini` 或本表；
4. 把“机型 + BIOS 版本 + 键位 + 配置写法”提 PR 到本文件。