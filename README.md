# PowerTap

基于 ESP32-C3 的非隔离市电功率检测 + 通断插座板，支持全球电网（85–265 VAC，50/60 Hz），负载最大 1440 W。

- MCU：ESP32-C3FH4（4P 排针 H3 串口烧录，按键 SW1 兼作 BOOT；日常升级走 OTA）
- 电源：BP2525F 非隔离 Buck，半波整流，直出 3.3 V，系统 GND = N
- 计量：BL0942（UART）+ 1 mΩ 分流
- 通断：宏发 HF163F-L16/3-HLT-L1 单线圈磁保持继电器（16 A 277 VAC）+ H 桥驱动
- 人机：一个按钮，用于手动通断

## 仓库结构

| 目录 | 内容 |
|---|---|
| `firmware/` | ESP32-C3 固件（ESP-IDF v5.5.4，C）：测量、继电器、BLE 配网、HTTP/WS、BLE GATT、OTA 回滚 |
| `host/` | Windows 上位机（.NET 10，WinUI 3）：后台服务把设备数据写进共享内存 `Global\PowerTap`；窗口负责 BLE 配网和显示读数 |
| `docs/` | 设计文档、器件选型、数据手册 |

## 文档

- [docs/peripherals.md](docs/peripherals.md)：外围器件确认、拓扑、GPIO 分配、BOM
- [docs/firmware.md](docs/firmware.md)：固件编译、配置、接口、OTA 与回滚
- [docs/shared-memory.md](docs/shared-memory.md)：共享内存格式，以及其他程序怎么读功率数据
- [docs/superpowers/specs/2026-12-13-firmware-host-design.md](docs/superpowers/specs/2026-12-13-firmware-host-design.md)：固件与上位机设计
- `docs/datasheets/`：设计依据的数据手册

## 快速开始

```powershell
pwsh firmware/build.ps1           # 编译固件
pwsh firmware/test_host/run.ps1   # 固件单元测试
dotnet test host/PowerTap.slnx    # 上位机单元测试
```

## 安全

整块板与市电非隔离。接市电时不要连接 PC 或示波器的地。按钮和外壳必须绝缘。
