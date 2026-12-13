# HANDOFF

## 当前状态（2026-12-13）

### 硬件
- 主芯片已选定：ESP32-C3FH4、BP2525F、BL0942、1 mΩ 分流、HF163F-L16/3-HLT-L1（16 A，3 V 灵敏型单线圈磁保持）。
- 外围器件已按数据手册确认，结果在 `docs/peripherals.md`。
- 原理图里还没有画外围器件。IO 还没定，BL0942 走 UART 还是 SPI 也还没定，固件都做成了可配置。

### 固件（`firmware/`）：可以编译，还没上过板
- 编译通过，没有警告。app 1.16 MB，OTA 分区剩 41%。DRAM 静态占用 42%。
- SPI 加 CF1 的配置也编译检查过。
- PC 端单元测试 29 个，全部通过。覆盖：BL0942 协议、电量累加、继电器时序、功率因数和过流判定、JSON 和 BLE 编码。
- 说明见 `docs/firmware.md`。

### 上位机（`host/`）
- 由 4 个项目组成：`PowerTap.Contracts`（共享内存布局）、`PowerTap.Device`（WebSocket、BLE、protocomm 配网）、`PowerTap.Service`（Windows 服务，写 `Global\PowerTap`）、`PowerTap.App`（WinUI 3，首页 / 配网 / 关于）。
- 37 个 xUnit 测试全部通过。protocomm 报文与 ESP-IDF 参考实现生成的字节逐一比对，完全一致。
- `pwsh host/publish.ps1` 用 AOT 发布服务和 App 到 `host/artifacts/`，没有警告。这个脚本会把 VS Installer 目录加进 PATH，因为 AOT 链接时要用到 vswhere。
- 冒烟测试：服务以控制台模式运行，Python 示例能读到 `Local\PowerTap`。
- 安装服务：`PowerTap.Service.exe --install`（需要管理员权限）。共享内存格式见 `docs/shared-memory.md`；C、C#、Python 读取示例在 `host/include` 和 `host/examples`。
- WinRT BLE 部分（扫描、配网传输、数据订阅）只保证能编译，还没有用硬件验证过。

## 本轮决定（2026-12-13 夜，用户授权我自行决定，请审阅）

设计文档 `docs/superpowers/specs/2026-12-13-firmware-host-design.md` 里标了“[我的决定]”的条目，摘要如下：

1. **配网复用 ESP-IDF 的 `wifi_provisioning`**（BLE，security 0），所以 `esp_prov.py` 和乐鑫手机 App 都能用。protocomm 会独占 NimBLE，所以分成两种模式：配网模式和正常模式（WiFi 加我们自己的 GATT 服务），配网成功后靠重启切换。
2. **没有用乐鑫的 `power_measure` 组件**，BL0942 驱动是自己写的。原因：它的有功功率是用 V×I 算的，功率因数小于 1 时结果错误；每读一个寄存器固定延时 55 ms；也不提供快速有效值和状态寄存器。自写的驱动用 UART 全参数包，一次读完全部参数，约 48 ms。
3. **上电策略默认“恢复上次状态”**，可以改成“总是断开”或“总是闭合”。过流跳闸时会把 NVS 里的状态写成“断开”。
4. **过流**：软件阈值 16 A，连续 2 次采样超限才跳。CF1（如果接了）的阈值是软件阈值的 125%，合闸后 1 s 内忽略，避开 PC 电源冷启动的浪涌。
5. **OTA 确认条件**：BL0942 读成功 3 次、拿到 IP、收到局域网请求，三条都满足才确认新固件；10 分钟内不满足就回滚。用 curl 刷完固件后如果没有任何客户端访问，好固件也会被回滚。
6. **进入配网模式不清旧 WiFi 配置**，有旧配置时 10 分钟超时，超时后回到正常模式。误触按钮不会让设备离线。
7. **局域网接口不鉴权**（和“不加密”一致）：同一局域网里的任何人都能通断继电器、刷固件。
8. **共享内存不提供事件对象**：自动复位事件一次只唤醒一个等待者，不适合多个读取方。读取方改为轮询 `update_count`。
9. **CPU 80 MHz，空闲降到 40 MHz**，WiFi 用 modem sleep。不开 light sleep：它会停掉 BL0942 的 UART，BLE 也要 32 kHz 晶振才能睡。
10. 第一版上位机不做托盘，只有服务和窗口。

## 首板验证清单

1. **第一次烧录必须带上本工程编出的 bootloader**（开了回滚）。bootloader 不能通过 OTA 升级。
2. 实测 BP2525F 的 Vout，确定 D3b（peripherals.md §2.3）。
3. 用功率计校核电压、电流、功率、电量四个系数（menuconfig → PowerTap → Calibration）。**电量系数**按手册算出 729.3 J/脉冲，评审代理提醒说 ESPHome 用的值换算后可能对不上，要重点核对。
4. 快速有效值的系数是经验值（和普通有效值用同一个），用它设 CF1 阈值前要先核对。
5. 继电器极性：如果置位和复位反了，在 menuconfig 里勾选 “Swap IN1/IN2”，不用改板。
6. 配网：分别用上位机、`esp_prov.py --transport ble --sec_ver 0`、手机 App 试一遍。
7. OTA：正常升级；刷一个故意不确认的固件，确认 10 分钟后会回滚；刷一个启动就崩溃的固件，确认能回滚。
8. 3.3 V 平均电流：联网空闲、持续推送、继电器动作三种情况下各测一次，决定第二版电感能否缩小。
9. 上位机服务（LocalSystem）里能不能用 BLE 兜底，需要实测。

## 待办

1. 画 PCB 前在 TC118S 和 DRV8837 之间二选一。如果选 TC118S，要确认 S 版手册里有没有输入内部下拉。
2. 在原理图中补齐外围器件（BOM 见 `docs/peripherals.md` §8）。定下 IO 后，同步更新 menuconfig 的默认值（`firmware/main/Kconfig.projbuild`）。
3. 首板实测 BP2525F 的 Vout，确定 D3b（§2.3）。
4. 调试晶振负载电容和 RF 匹配。
5. 按上面的清单做首板验证。

## 原理图与 EDA 工具（2026-12-13）

- 原理图第一版已在嘉立创EDA 工程 PowerTap（Schematic1 / P1，A3）画完并保存，预览见 `docs/schematic_v1.png`，位号对照见 `docs/peripherals.md` §12。DRC 只剩 K1 的一条属性警告；网表已逐个网络核对。
- 嘉立创EDA 的官方 MCP 只装在本项目：`.mcp.json` 里的 `easyeda`（`lceda-pro --mcp stdio`）。新开会话后 MCP 工具才会加载；本次是直接用 `lceda-pro invoke / doc` 命令行画的。
- 画图约定：除 GND 用符号外，所有网络用网络标签；晶振电路用 0402，其他阻容用 0603；天线暂不放；U4（DRV8837C）和 U5（TC118S）都画上，只贴一颗。
- 待办：核对 K1 封装的线圈脚和触点脚；补 U1 供应商编号；放天线；开始 PCB。
- 2026-12-13 修改：VDD_SPI 按乐鑫官方做法改为独立网络 + 1 µF；按键改接 GPIO9 兼作 BOOT（网络 KEY_BOOT），GPIO8 加 10 kΩ 上拉，新增 4P 烧录排针 H3（3V3、TXD、RXD、GND）。“无烧录口、只走 OTA”的约束已取消。
- 2026-12-13 修改：BL0942 改用三线 SPI（SEL 接 3V3；SCLK=GPIO4，SDI=GPIO5，SDO=GPIO3），CF1 改接 GPIO10。固件默认接口已切到 SPI。
