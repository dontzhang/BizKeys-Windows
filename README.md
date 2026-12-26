# BizKeys — 让商务本上“没人管”的协作键重新工作

> 惠普 EliteBook / ZBook / ProBook 等商务本，键盘右上角 F12 之后往往有 3 个“协作键”
> （显示器图标的**共享屏幕**键、**接听**、**挂断**，F12 本身是**日历**键）。
> 它们本来是给 Skype for Business 用的；Skype 退役后这些键就按了没反应，惠普也没给它们提供
> “可编程键”设置界面。**BizKeys 把 F12 及其右侧那三个键重新映射成：一键启动软件、打开文件/网址、发送快捷键、输入文字……**

- 单文件 C# 小程序，**不需要安装任何运行时**（Win10/11 自带的 .NET Framework 4.x 即可）
- 纯本地、无网络、无驱动安装、不改注册表键盘布局（只读写自己的配置 + 可选开机自启项）
- 同时支持两类事件源：**HP BIOS WMI 硬件事件（`hpqBEvnt`）** 与 **键盘扫描码（低级钩子）**，方便适配不同品牌商务本
- 内置“**学习模式 / 识别按键**”窗口：按一下键就知道该写什么配置，方便大家给更多机型提 PR
- MIT 开源

---

## 1. 快速开始

```
BizKeys\
├─ BizKeys.cs      源码（单文件，C# 5 / .NET Framework 4.x）
├─ BizKeys.ini     配置文件（映射规则）
├─ build.bat       一键编译（用 Windows 自带的 csc.exe，无需 Visual Studio）
├─ bin\BizKeys.exe 已编译好的程序
└─ docs\DEVICES.md 各机型按键事件号收录表（欢迎提 PR）
```

1. 双击 `bin\BizKeys.exe`，系统托盘（右下角）出现图标，程序开始按 `bin\BizKeys.ini` 工作。
2. **不知道按键对应什么事件？** 右键托盘图标 → “**识别按键（学习模式）…**”，然后按一下 F12 / 共享键 / 接听 / 挂断。
   窗口里每按一次就多一行，形如（下图为 HP EliteBook 735 G5 的实测输出）：

   ```
   [16:02:15]  KEY      scan=0x64  extended=no   vk=0x7C   ==>  scan:0x64 =
   [16:02:17]  KEY      scan=0x6D  extended=no   vk=0x85   ==>  scan:0x6D =
   [16:02:19]  KEY      scan=0x66  extended=no   vk=0x7E   ==>  scan:0x66 =
   [16:02:21]  KEY      scan=0x65  extended=no   vk=0x7D   ==>  scan:0x65 =
   ```

   如果某台机器走的是 BIOS WMI 事件，则会显示 `HP-WMI  EventID=0x..  EventData=0x..  ==>  hpwmi:0x..:0x.. =`。

3. 选中那一行 → 点“**复制该行配置写法**” → 粘贴到 `BizKeys.ini`，在等号右边写上动作，例如：

   ```ini
   hpwmi:0x1D:0x21A5 = run="C:\Program Files\Notepad++\notepad++.exe"
   ```

4. 保存 `BizKeys.ini` → 托盘图标右键 → “**重新加载配置**”。按下那个键，软件就启动了。
5. 想开机自动生效：托盘右键勾选“**开机自启动**”（或命令行 `BizKeys.exe --install`）。

> 小提示：Win10/11 的托盘默认会折叠图标，点任务栏右下角的 `^` 就能看到 BizKeys 的图标。
> 双击托盘图标也可以直接打开“学习模式”窗口。

---

## 2. 它为什么能让这些键“起死回生”（原理）

以 HP EliteBook 735 G5 为例（实测：BIOS Q81 Ver.01.29.00，Windows 10 LTSC）：

| 键位 | 键面图标 | 原功能 | 按下后系统实际收到的信号 | 配置写法 |
|---|---|---|---|---|
| F12 | 日历（小格子） | Skype 日历 | `Ctrl + Alt + F13`（扫描码 0x64） | `scan:0x64` |
| F12 右边第 1 个 | 显示器 | 共享屏幕 | `Ctrl + Alt + F22`（扫描码 0x6D） | `scan:0x6D` |
| F12 右边第 2 个 | 电话听筒 | 接听来电 | `Alt + F15`，紧跟一个左 Win 键（0x66） | `scan:0x66` |
| F12 右边第 3 个 | 带箭头听筒 | 挂断 / 拒接 | `Ctrl + Alt + F14`（扫描码 0x65） | `scan:0x65` |

- 这 4 个键被惠普的键盘控制器“翻译”成了键盘上**根本不存在**的功能键组合（F13 / F14 / F15 / F22）。
  原本是惠普自带的 **HP Hotkey Support**（`QLBController.exe` + `KeyboardHook.dll`）把它们拦截下来、
  再去拉起 Skype for Business；Skype 退役后，按了就等于什么都没发生——普通程序收到的只是几个“没有字符”的
  功能键组合，所以你感觉“没反应”。
- 这也解释了为什么 `KeyTweak` 之类的扫描码重映射工具读出来的值很怪、改了也没用：
  它看到的不是普通键，而且系统里还有惠普的钩子在抢这些组合。
- **BizKeys 的做法**：用低级键盘钩子 `WH_KEYBOARD_LL` 直接拦截这些“怪扫描码”（`scan:0x64` 等），
  匹配到就执行你在 `BizKeys.ini` 里写的动作；并把触发键本身的按下/抬起都**吃掉**，
  接听键后面跟的那个 Win 键也会在 500ms 内被吃掉——所以不会多出奇怪输入，也不会弹出开始菜单。
  （Ctrl/Alt 的按下在触发键之前就已经到达系统，但它们单独按下不会产生任何作用。）
- 另外，**有些惠普机型**（如 OMEN 系列的 OMEN 键，或走 BIOS 硬件事件的新机型）的按键不是扫描码，
  而是通过 BIOS 的 WMI 事件类 `root\wmi: hpqBEvnt` 上报 `EventID` / `EventData`。
  BizKeys 同时支持订阅 `hpqBEvnt`（`hpwmi:0xID[:0xDATA]` 规则），左键监听 + WMI 订阅两条路都通吃。

---

## 3. 配置语法（BizKeys.ini）

```ini
# 注释以 # 或 ; 开头
事件 = 动作 [; 动作 ...]
```

### 3.1 事件写法（等号左边）

| 写法 | 含义 | 示例 |
|---|---|---|
| `hpwmi:0xID` | 匹配 HP-WMI 事件的 `EventID`（十六进制） | `hpwmi:0x21` |
| `hpwmi:0xID:0xDADA` | 同时精确匹配 `EventID` 和 `EventData`（同一 ID 有多个键时用） | `hpwmi:0x1D:0x21A5` |
| `scan:0xNN` | 匹配键盘扫描码（非扩展） | `scan:0x29` |
| `scan:0xE0NN` | 匹配扩展扫描码（如带 E0 前缀的方向键、小键盘等） | `scan:0xE029` |

> 事件号都是十六进制，写不写 `0x` 都行（`hpwmi:1D` 等同 `hpwmi:0x1D`）。

### 3.2 动作写法（等号右边，可用 `;` 串联多个动作，按顺序执行）

| 动作 | 说明 | 示例 |
|---|---|---|
| `run=程序 [参数]` | 启动程序。含空格路径请加双引号；相对路径相对 ini 所在目录；也可只写程序名（走 PATH / App Paths） | `run="C:\Program Files\Tencent\WeChat\WeChat.exe"`<br>`run=notepad.exe C:\a\b.txt` |
| `open=目标` | 用系统默认程序打开：文件、文件夹、网址、`mailto:` 等 | `open=https://www.example.com`<br>`open=D:\资料\周报` |
| `hotkey=组合键` | 模拟按下组合键。修饰键 `ctrl/alt/shift/win` + 主键：字母、数字、`F1`~`F24`、`enter esc tab space backspace delete insert home end pageup pagedown up down left right printscreen capslock numlock pause volumeup volumedown volumemute mediaplaypause medianext mediaprev mediastop` 等 | `hotkey=ctrl+alt+t`<br>`hotkey=win+shift+s` |
| `text=文字` | 模拟键入一段文字（`\n` 表示回车） | `text=hello world\n` |
| `none` | 什么都不做（用于 `scan:` 时只吃掉按键，避免误输入字符） | `scan:0x29 = none` |

### 3.3 示例配置

```ini
# HP EliteBook 735 G5 实测值（这 4 行就是 BizKeys.ini 里的默认演示动作，把右边换成你自己的软件即可）
scan:0x64 = run=calc.exe                 # F12 日历键        → 计算器
scan:0x6D = hotkey=win+shift+s           # 显示器键 共享屏幕 → 系统截图
scan:0x66 = run=notepad.exe              # 听筒键 接听       → 记事本
scan:0x65 = hotkey=win+e                 # 带箭头听筒 挂断   → 文件资源管理器

# 其他写法
scan:0x64 = open=https://fanyi.baidu.com
scan:0x6D = run="C:\Program Files\Tencent\WeChat\WeChat.exe"
scan:0x66 = hotkey=ctrl+alt+t ; text=hello\n
scan:0x65 = none

# 走 WMI 的惠普机型（学习模式里显示 HP-WMI 行时用这种写法）
hpwmi:0x1D:0x21A5 = run=notepad.exe
```

---

## 4. 命令行参数

```
BizKeys.exe                    后台运行（托盘图标），按 BizKeys.ini 执行映射
BizKeys.exe --learn            直接打开“识别按键（学习模式）”窗口
BizKeys.exe --config <文件>    指定配置文件路径（默认 exe 同目录的 BizKeys.ini）
BizKeys.exe --install          设置开机自启动（写入 HKCU\...\Run\BizKeys）
BizKeys.exe --uninstall        取消开机自启动
BizKeys.exe --run-action "动作"  单独测试动作，例如 --run-action "open=notepad.exe"
BizKeys.exe --selftest         自检（结果写到 %LOCALAPPDATA%\BizKeys\selftest.log）
BizKeys.exe --quiet            配合 --install/--uninstall 使用，不弹提示框
BizKeys.exe --help             用法
```

- 日志：`%LOCALAPPDATA%\BizKeys\bizkeys.log`（托盘菜单“查看日志”可打开）
- 程序是单实例的；再次双击会提示已在运行。

---

## 5. 编译（不需要 Visual Studio）

Windows 10/11 自带的 .NET Framework 4.x 里就有 `csc.exe`：

```bat
build.bat
```

或手动：

```bat
"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ ^
  /out:bin\BizKeys.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll BizKeys.cs
```

- 语言/框架：C# 5 语法，.NET Framework 4.x，WinForms + System.Management，无第三方依赖。
- 也可直接用 Visual Studio / Rider 打开（把 `BizKeys.cs` 建成 WinExe 项目并引用上述 3 个程序集即可）。

---

## 6. 支持哪些机器 / 如何为你的机型贡献

- **惠普商务本（EliteBook / ZBook / ProBook，带 Share / Call 键的机型）**：走 `hpwmi:` 事件。
  原理上同代（G3~G8 等，只要 BIOS 有 `hpqBEvnt` 的 `EventID`）都可用，只是事件号可能因机型/BIOS 而不同。
- **其他品牌 / 走扫描码的机型**：用“学习模式”窗口看那一行是 `KEY scan=0x..` 还是 `HP-WMI EventID=..`，按对应写法填即可。
- 各机型已确认的事件号收录在 [`docs/DEVICES.md`](docs/DEVICES.md)，欢迎 PR 补充自己的机型。
- 也欢迎给学习模式窗口加功能（例如自动生成 ini 片段、自动试触发等）。

---

## 7. 常见问题

**Q：按了键，学习模式窗口里什么都没出现？**
A：确认窗口是刚打开的、按键是键盘右上角那四个（不是 F1~F11）；有些键需要先按住 `Fn` 或用 `Fn+Esc` 解除 Fn 锁定。
另外惠普机器请确认 `HP Hotkey Support` 服务存在（默认在跑，本程序不依赖它，但 BIOS 的 `hpqBEvnt` 类必须存在）。

**Q：会不会和我原来的惠普热键冲突？**
A：不会。BizKeys 只“旁听”同一个 WMI 事件，不改惠普驱动；扫描码规则才会“吃掉”按键（而且只吃你写进 ini 的那些）。

**Q：安全吗？**
A：纯本地运行、无网络请求；源码公开（MIT）；不安装驱动、不改系统键盘布局；开机自启只写当前用户的一个 Run 项。

**Q：能映射成“多媒体键”吗？**
A：`hotkey=mediaplaypause`、`hotkey=volumeup` 等都可以；也可以 `run=` 任意播放器或脚本。

---

## 8. 更新记录

- **v0.1.1**
  - 修复：`hotkey=` / `text=` 动作在协作键触发时失效。原因：惠普协作键会先合成按下 Ctrl / Alt（接听键还带一个 Win），
    这些修饰键在触发键之后约 100~150ms 才抬起；若立刻 `SendInput`，`win+shift+s` 会变成 `Ctrl+Alt+Win+Shift+S`。
    现在发送前会等待修饰键全部松开（最多 500ms）。
  - 修复：按住协作键不放时，键盘“自动重复”不再反复触发动作（重复的按下事件直接吞掉）。
  - 新增：触发后 500ms 内出现的左 Win 键（接听键附带）一并吞掉，避免弹出开始菜单。
- **v0.1.0** 首个版本：扫描码钩子 + HP-WMI 订阅 + 学习模式 + ini 配置

## 9. 许可证

[MIT](LICENSE)