# AGENTS.md

给在本仓库工作的 AI 代理和协作者的约定。

## 项目性质

- 硬件：原理图和 PCB 用嘉立创 EDA。
- 固件：`firmware/`，ESP32-C3，基于 ESP-IDF v5.5.4，本机路径 `C:\Espressif\v5.5.4\esp-idf`。
- 上位机：`host/`，.NET 10，WinUI 3，结构参考 `D:\MyProj\Fantec`。
- 设计决策记录在 `docs/`。

## 已确定的设计约束（改动前先和用户确认）

- 非隔离，**半波整流，GND = N**。不要改成全桥，否则 BL0942 的分流采样会失效。
- **不放防护件**：没有保险丝、保险电阻、压敏电阻、ESD/TVS。这是用户的明确要求。
- **板上只有一个按钮**（SW1，接 GPIO9），用于通断继电器，同时兼作 BOOT。4P 排针 H3（3V3、TXD、RXD、GND）用于串口烧录，日常升级走 OTA。GPIO8 必须上拉（下载模式要求 GPIO8 = 1）。
- WiFi/BLE 发射与继电器动作不会同时发生，供电按这个前提设计。用户实测电流远低于乐鑫建议的 500 mA。
- 负载最大 1440 W，支持全球电网（85–265 VAC，50/60 Hz）。在 100 V 下为 14.4 A，继电器 HF163F-L16 额定 16 A。
- 不加 VDD3P3 的 LC 滤波。
- **小体积优先**：电阻电容默认 0603，晶振 3225。高压分压电阻用 0805（0603 耐压不够），分流电阻 2512。

## 工作方式

- 所有器件参数要以 `docs/datasheets/` 中的手册为准。手册未给出的值，标注为“经验值”。
- 用中文写文档。
- 固件必须实现 OTA 回滚。上电后要把继电器驱动到确定状态。线圈脉冲 100 ms，H 桥两路不能同时为高。
- 不用 eFuse，不做任何加密：不开安全启动，不加密 flash，配网用 security 0，HTTP 明文（用户 2026-12-13 确认）。
- 继电器通断只能在设备侧操作：按钮、WiFi（HTTP 接口和网页）、BLE。上位机不提供通断功能。
- 一台 PC 只对应一个设备，不做多设备支持。
- 固件省电优先：CPU 最高 80 MHz，开动态调频。
- 优先复用 ESP-IDF 官方组件和开源实现，不要闭门造车。

## 验证命令

- 固件编译：`pwsh firmware/build.ps1`。从 Git Bash 调用会被 MSYS 环境拦下，要在 PowerShell 里运行。
- 固件纯逻辑单元测试：`pwsh firmware/test_host/run.ps1`（MSVC + IDF 自带的 Unity）。
- 固件另一套配置（SPI + CF1）的编译检查：`pwsh firmware/test_host/build_variant.ps1`。
- 上位机：`dotnet test host/PowerTap.slnx`。
