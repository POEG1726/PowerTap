# PowerTap 固件与 Windows 上位机设计

日期：2026-12-13。状态：待用户审阅。

标“**[我的决定]**”的条目是用户睡前授权我自行决定的，请审阅时重点看。

---

## 1. 目的

PowerTap 是一个插座，专门给一台 PC 用，测这台 PC 从墙上取的功率。

- **固件**（ESP32-C3）：测量、继电器通断、配网、OTA。WiFi 和 BLE 同时启用。
- **Windows 上位机**：只做两件事。
  1. 用 BLE 给设备配网。
  2. 把设备能给的全部数据写进一块命名共享内存，任何程序都可以读。
- **继电器通断只能在设备侧操作**：设备上的按钮、WiFi（HTTP 接口加一个网页）、BLE。上位机不提供通断。

## 2. 目标、非目标、反目标

**目标**
- 板子没有 RST、BOOT 和烧录口，所以 OTA 永远不能把设备变砖。新固件必须带回滚，自检不过就回到旧版本。
- 局域网断开时，数据自动改走 BLE。
- 共享内存格式固定、有版本号、有文档。C、C#、Python 都能直接读。
- 尽量复用 ESP-IDF 官方组件、官方工具和开源实现。

**非目标**
- 多设备：一台 PC 只对应一个设备。
- 云端、Home Assistant、MQTT。
- 波形：BL0942 的波形是 7.8 kSPS，UART 读不了这么快。
- 上位机控制继电器。

**反目标**（技术上能用，但做成这样就算失败）
- 一次 OTA 后设备再也连不上。
- 共享内存读到写了一半的数据。
- 继电器在上电、重启或 OTA 时处于不确定状态，或者 H 桥两路同时为高。

## 3. 约束

- AGENTS.md 里的全部硬件约束都适用。
- **不使用 eFuse，不做任何加密**：不开安全启动，不加密 flash，配网用 protocomm security 0，HTTP 明文。（用户 2026-12-13 确认）
- IO 还没定，BL0942 的接口也还没定。所有引脚和接口都放进 Kconfig（menuconfig），默认值取自 `docs/peripherals.md` §6。
- 工具链：本机有 ESP-IDF v5.5.4（`C:\Espressif\v5.5.4\esp-idf`）、.NET SDK 10.0.404。
- 上位机参考 `D:\MyProj\Fantec`：WinUI 3、.NET 10、AOT、只支持 x64、自带 Windows App SDK、NSIS 安装包。

## 4. 方案比较

### 4.1 配网

| 方案 | 做法 | 取舍 |
|---|---|---|
| **A. ESP-IDF `wifi_provisioning`（选中）** | 官方配网管理器走 BLE，用 security 0。上位机用 C# 实现 protocomm 客户端，对照 `tools/esp_prov` 写 | 复用官方实现，自带 WiFi 扫描和失败原因上报；乐鑫官方手机 App "ESP BLE Provisioning" 也能配网。代价是 C# 要写 protobuf 和 GATT 查找逻辑 |
| B. 自定义 GATT 写入 SSID 和密码 | 自己定义一个特征值 | 两边代码都最少，但要重新发明扫描、状态和错误上报，手机 App 也用不了 |

protocomm 的 BLE 传输会独占 NimBLE（自己初始化协议栈、注册 GATT 表），没法在同一个 GATT 表里并存我们自己的服务。**[我的决定]** 所以按模式分开：

- 配网模式：只跑 `wifi_provisioning`。配网成功后重启。
- 正常模式：WiFi 加我们自己的 NimBLE GATT 服务。

靠重启切换模式，比在运行中拆装协议栈稳。

### 4.2 BL0942 驱动

| 方案 | 取舍 |
|---|---|
| 乐鑫 `espressif/power_measure` 0.2.2 | 已读源码，不用。原因：(1) 有功功率是用 V×I 算的，只从 WATT 寄存器取符号，功率因数小于 1 时结果错误；(2) 每读一个寄存器都固定延时 55 ms，读一组参数要 300 多毫秒；(3) 不提供快速有效值、STATUS 和 CF1 过流配置；(4) 会顺带引入 i2c_bus 依赖 |
| **自写驱动（选中）** | 按手册 V1.04 实现。UART 用“全参数包”读法（§3.2.6）：发 2 个字节，收 23 个字节，4800 bps 下约 48 ms 读完全部参数。SPI 按寄存器逐个读。帧格式和校验算法参考 power_measure（Apache-2.0）和 ESPHome 的实现思路，代码不照抄 |

### 4.3 PC 端数据通路

| 方案 | 取舍 |
|---|---|
| **局域网优先，BLE 兜底（选中）** | 局域网用 WebSocket 推送，带宽和距离都好；局域网断开后，后台服务改用 BLE 订阅通知 |
| 只用 BLE | PC 不一定有蓝牙，连接距离和稳定性也差 |
| 只用局域网 | 不符合“BLE 也要能传数据” |

### 4.4 上位机进程结构

| 方案 | 取舍 |
|---|---|
| **Windows 服务加 WinUI 窗口（选中，照 Fantec）** | 只有服务（LocalSystem）能创建 `Global\` 共享内存，让所有会话、所有用户、其他服务都能读；窗口关掉数据也不断 |
| 只有托盘进程 | 只能创建 `Local\` 对象，其他会话和服务读不到；没人登录时也没有数据 |

**[我的决定]** 第一版不做托盘，只有服务和窗口两个进程。需要托盘时照 Fantec 的写法再加。

---

## 5. 固件设计

### 5.1 工程

- 位置：`firmware/`，ESP-IDF v5.5.4，用 C 写，目标芯片 esp32c3。
- 分区（4 MB flash）：nvs 24K、otadata 8K、phy_init 4K、ota_0 1.9M、ota_1 1.9M。不设 factory 分区。
- 开启 `CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE`。
- **bootloader 不能通过 OTA 升级**，所以第一次烧录时必须带上开了回滚的 bootloader。

### 5.2 组件

| 组件 | 职责 |
|---|---|
| `board`（Kconfig） | 全部引脚和 BL0942 接口选择（UART/SPI）。未接的引脚填 -1 |
| `relay` | H 桥驱动，脉冲 100 ms。软件互锁：先把两路都拉低，再拉高其中一路，绝不让两路同时为高。线圈两次动作之间至少隔 100 ms。上电先把两路都拉低，再按上电策略打一个确定的脉冲。状态存在 NVS |
| `button` | GPIO 内部上拉，消抖 30 ms。短按切换通断。长按 10 s：清除 WiFi 配置，进入配网模式并重启 |
| `bl0942` | UART/SPI 两种接口；全参数包解析；单位换算；STATUS 状态位；可选 CF1 过流输出（O_C） |
| `meter` | 每 400 ms 采样一次，计算视在功率、功率因数、累计电量。累计电量存 NVS，掉电不丢。过流保护在这里 |
| `netmgr` | 管理模式（配网 / 正常）和 WiFi STA。mDNS 主机名为 `powertap`（Kconfig 可改） |
| `prov` | 封装 `wifi_provisioning`：BLE、security 0，设备名 `PowerTap-XXXX`，加一个自定义端点 `powertap-info`（返回 MAC、固件版本、主机名） |
| `api_http` | 基于 `esp_http_server` 的 REST 接口、WebSocket 推送、内嵌网页、OTA 上传 |
| `ble_svc` | 正常模式下的 NimBLE GATT 服务：数据通知、继电器、命令、信息 |
| `ota` | 接收固件、自检、确认或回滚 |

### 5.3 BL0942 换算（按手册公式计算；首板要用功率计校核）

手册里 Vref = 1.218 V。分压比 k = 470 / (4×487 k + 470) = 2.4121e-4，分流 1 mΩ。

| 量 | 公式 | 系数 |
|---|---|---|
| 电压 | V_RMS = 73989 × Vp(mV) / Vref | 14652.9 LSB/V |
| 电流 | I_RMS = 305978 × Vi(mV) / Vref | 251213 LSB/A（快速有效值同系数，经验值） |
| 有功功率 | WATT = 3537 × Vi(mV) × Vp(mV) / Vref²，有符号 | 575.1 LSB/W |
| 电量 | 每个 CF 脉冲的时间 t = 1638.4 × 256 / WATT 秒 | 每个脉冲 729.3 J，即每 kWh 4936 个脉冲 |
| 频率 | f = 2 × 500 kHz / FREQ | |

- 这些系数都放进 Kconfig，以浮点数形式填写，方便校准后修改。
- MODE 寄存器设 `CF_CNT_ADD_SEL=1`（按绝对值累加），按频率设 `AC_FREQ_SEL`，`RMS_UPDATE_SEL=400 ms`。
- CF_CNT 是 24 位，按回绕计算增量。
- 视在功率 S = V×I，功率因数 PF = P/S（S 很小时 PF 记为 0）。
- **[我的决定]** 电流方向反了时，固件取 |P| 并保留方向位；累计电量按绝对值累加。

### 5.4 继电器策略

- **[我的决定]** 上电策略默认“恢复上次状态”，可选“总是断开”“总是闭合”，通过 HTTP 或 BLE 设置，存在 NVS。理由：这个插座给 PC 供电，类似主板的“来电恢复”。注意：无论选哪个，上电都会实际打一次脉冲，所以继电器状态总是确定的。
- **过流**：|I| 超过 `CONFIG_PT_OVERCURRENT_A` 持续 2 个采样周期即断开，默认 16 A。如果接了 CF1，BL0942 的过流输出直接触发中断断开，不用等采样。
  - **[我的决定]** CF1 的快速阈值设为软件阈值的 1.25 倍，默认 20 A。合闸后 1 s 内忽略 CF1，避开 PC 电源冷启动的浪涌。
  - 跳闸时立即把 NVS 里的继电器状态写成“断开”。这样即使上电策略是“恢复上次状态”，重启后也不会合上过载的负载。跳闸标志在用户手动合闸时清除。
- **射频与线圈动作**：固件只能约束自己的应用层发送，即动作的 100 ms 内暂停 WebSocket 推送和 BLE 通知。协议栈自己发的 ACK 和信标无法控制。按 peripherals.md §7 的数字，两者叠加约 420 mA，仍在 BP2525F 连续 500 mA 以内。

### 5.5 OTA 与回滚（防砖）

- 上传：`POST /api/ota`，请求体就是原始 .bin，写到另一个 OTA 槽位。写完后设置启动分区并重启。
- 新固件启动后处于待验证状态，满足下面全部条件才调用 `esp_ota_mark_app_valid_cancel_rollback()`：
  1. BL0942 连续 3 次读取成功；
  2. WiFi 拿到 IP；
  3. 从局域网收到至少一次成功的 HTTP 或 WebSocket 请求。这证明新固件还能再接收 OTA。PC 服务上线后几秒内就会自动满足。
- 10 分钟内（`CONFIG_PT_OTA_CONFIRM_TIMEOUT_S`）没满足就主动重启，bootloader 会自动回滚到旧版本。
- 固件崩溃导致的重启也会回滚：待验证状态下重启，bootloader 会自动回退。

### 5.5.1 配网模式规则（[我的决定]）

- 继电器、按钮、BL0942 采样在任何模式下都照常工作，它们在选择模式之前就启动了。
- 进入配网模式时**不清除**旧的 WiFi 配置，只设一个 NVS 标志。配网成功后新配置覆盖旧配置，然后重启。
- 配网模式超时 10 分钟。超时后，如果有旧配置，就清掉标志、重启回正常模式；没有旧配置就一直留在配网模式。这样误触长按或误调 `/api/provision` 都不会让设备永久离线。
- 有配置但连不上路由器时，留在正常模式不断重连（BLE 照常可用），不会自动进入配网模式。
- NVS 键只增不改，保证回滚后旧固件仍能读取新固件写的数据。
- OTA 确认条件 3 里，任何局域网 HTTP 请求都算数，包括浏览器打开网页。用 curl 刷完固件后，如果 10 分钟内没有任何客户端访问，即使固件是好的也会回滚。这是预期行为。

### 5.6 HTTP 接口（正常模式，端口 80，不鉴权，明文）

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/` | 内嵌网页：实时读数、通断按钮、上电策略、上传 OTA 固件 |
| GET | `/api/info` | 固件版本、MAC、BLE 地址、主机名、IP、运行时长、复位原因、OTA 状态 |
| GET | `/api/state` | 一次快照，JSON 字段与 WebSocket 推送相同 |
| GET | `/ws` | WebSocket，每 400 ms 推一条 JSON |
| POST | `/api/relay` | `{"on":true}` |
| POST | `/api/config` | `{"power_on":"last"\|"off"\|"on"}` |
| POST | `/api/energy/reset` | 清零累计电量 |
| POST | `/api/provision` | 清除 WiFi 配置并进入配网模式 |
| POST | `/api/ota` | 上传固件 |

**[我的决定]** 局域网接口不做鉴权。这和“不做任何加密”的要求一致，代价是同一局域网里的任何人都能通断继电器、刷固件。

### 5.7 BLE GATT（正常模式）

- 自定义 128 位服务 UUID。广播名 `PowerTap`，广播包里带服务 UUID。
- MTU 由固件设置首选值 256（`CONFIG_BT_NIMBLE_ATT_PREFERRED_MTU`）。WinRT 不能主动请求 MTU，上位机读取 `GattSession.MaxPduSize`，不够 56 字节时在日志里报错。
- NimBLE 只允许 1 个连接。服务处于 BLE 兜底时占着这个连接，所以 App 配网前要先通过 pipe 发 `ble_release`，让服务暂停 BLE 5 分钟。

| 特征 | 属性 | 内容 |
|---|---|---|
| Sample | read、notify | 二进制小端结构体 v1（§7.2），每 400 ms 通知一次 |
| Relay | read、write、notify | 1 字节：0 断开，1 闭合 |
| Command | write | 1 字节：1 进入配网，2 清零电量；3 设置上电策略，后跟 1 字节策略值 |
| Info | read | JSON，内容同 `/api/info` |

### 5.8 内存与共存

- NimBLE 只做外设角色，最多 1 个连接。WiFi 和 BLE 共存用 ESP-IDF 默认配置。
- 先编译验证 4 MB flash 和 RAM 是否够用；不够再调 NimBLE 和 lwIP 的缓冲区。

---

## 6. 上位机设计

### 6.1 解决方案（`host/PowerTap.slnx`，结构照 Fantec）

| 项目 | 职责 |
|---|---|
| `PowerTap.Contracts` | 共享内存布局（C# 结构体）、设备数据记录、JSON 源生成上下文（为 AOT） |
| `PowerTap.Device` | 设备通信：WebSocket 客户端、BLE 数据客户端、protocomm 配网客户端（Google.Protobuf，`.proto` 从 ESP-IDF 复制，Apache-2.0） |
| `PowerTap.Service` | Windows 服务，服务名 `PowerTap`：连接设备 → 写共享内存；named pipe 提供状态查询，并接收“绑定设备”“忘记设备”两个命令 |
| `PowerTap.App` | WinUI 3 窗口：实时读数（直接读共享内存，等于自己先用一遍这个公开接口）、配网向导、服务状态 |
| `tests/PowerTap.Tests` | xUnit：共享内存读写、数据解析、protobuf 编码、BLE 样本解码 |

### 6.2 设备发现与绑定

- 设备主机名固定为 `powertap.local`。Windows 10 及以后系统原生能解析 mDNS 的 .local 名字。
- 配网时，App 通过 `powertap-info` 端点拿到设备 MAC 和 BLE 地址，再通过 pipe 交给服务，服务存到 `%ProgramData%\PowerTap\device.json`。
- 服务连接顺序：
  1. 先连 `ws://<主机名或上次记下的 IP>/ws`。
  2. 连续 10 s 连不上，就改连 BLE（用记下的 BLE 地址；没有记录就扫描广播名）。收到 `ble_release` 后，5 分钟内不连 BLE。
  3. BLE 期间每 30 s 试一次局域网，局域网通了就切回去。
- 设备已经由手机配过网时，服务按主机名直接能连上，连上后从 `/api/info` 补记 BLE 地址。

### 6.3 共享内存 v1

- 对象：`Global\PowerTap`，大小 4096 字节。由服务创建，安全描述符为 SYSTEM 完全控制、Everyone 只读（含低完整性级别进程）。AppContainer（UWP/商店应用）进程不在支持范围内。
- **[我的决定]** 不提供事件对象。自动复位事件一次只能唤醒一个等待者，多个读取方会互相抢。读取方按自己的节奏轮询，用 `update_count` 判断有没有新数据；数据本来就每 400 ms 才更新一次。
- 一致性：序号锁（seqlock）。写入方先把 `seq` 加 1 变成奇数，写数据，再加 1 变回偶数。读取方先读 `seq`，若为奇数就重读；复制完数据再读一次 `seq`，前后一致才算有效。
- 所有字段小端、自然对齐。布局见 §7.1，C 头文件放在 `host/include/powertap_shm.h`，另附 C# 和 Python 示例。

### 6.4 App 界面（WinUI 3，中文，风格照 Fantec）

- **首页**：大号功率读数，下面是电压、电流、功率因数、频率、累计电量、继电器状态（只读）、链路（局域网 / BLE / 离线）、信号强度、固件版本。
- **配网**向导：
  1. 扫描 BLE，列出处于配网模式的 `PowerTap-XXXX`。已配网的设备会列为 `PowerTap`，可以发命令让它进入配网模式。
  2. 让设备扫描 WiFi，显示列表，用户输入密码。
  3. 下发配置，显示进度和失败原因。
  4. 成功后把设备绑定给服务。
- **关于**：共享内存名称、字段文档链接、版本号。

### 6.5 打包

照 Fantec 的 `build/package.ps1` 加 NSIS：安装服务（自动启动）和 App。第一版可以先只交付 `dotnet publish` 的产物，安装包放到后面。

---

## 7. 数据格式

### 7.1 共享内存（v1）

```c
#pragma pack(push, 8)
typedef struct {
    uint32_t magic;          // 'PTAP' = 0x50415450
    uint16_t version;        // 1
    uint16_t header_size;    // sizeof(PowerTapShmHeader)
    uint32_t total_size;     // 4096
    volatile uint32_t seq;   // 序号锁，奇数表示正在写
    uint64_t update_count;   // 写入次数
} PowerTapShmHeader;          // 24 字节

typedef struct {
    int64_t  pc_time_unix_ms;     // PC 收到这条数据的时间
    uint64_t device_uptime_ms;
    uint32_t device_seq;          // 设备侧样本序号
    uint32_t flags;               // 见下
    double   voltage_v;
    double   current_a;
    double   current_fast_a;
    double   power_w;             // 有功功率（带符号）
    double   apparent_va;
    double   power_factor;
    double   frequency_hz;
    double   energy_wh;           // 设备累计电量
    double   chip_temp_c;
    int32_t  rssi_dbm;            // 设备的 WiFi STA 信号强度，没连上 WiFi 时为 0
    uint32_t status_raw;          // BL0942 STATUS 寄存器原值
    char     fw_version[32];
    char     ip[16];
    uint8_t  mac[6];
    uint8_t  ble_addr[6];
} PowerTapShmData;
#pragma pack(pop)
```

flags：bit0 在线，bit1 链路=局域网，bit2 链路=BLE，bit3 继电器闭合，bit4 过流跳闸，bit5 空载，bit6 功率反向，bit7 数据过期（超过 3 s 没有新数据）。

### 7.2 BLE Sample 特征（v1，小端，打包）

`u8 ver=1, u8 flags, u16 reserved, u32 seq, u32 uptime_s, f32 V, f32 I, f32 I_fast, f32 P, f32 S, f32 PF, f32 Hz, f64 Wh, f32 temp, i8 rssi, u8 status_lo, u16 reserved` = 56 字节。上位机连接后请求 MTU 至少 64。

### 7.3 WebSocket / `/api/state` JSON

```json
{"seq":123,"uptime_ms":456000,"v":230.1,"i":0.52,"i_fast":0.53,"p":110.2,"s":119.6,
 "pf":0.92,"hz":50.0,"wh":1234.5,"temp":41.2,"rssi":-55,"relay":true,
 "oc":false,"creep":false,"rev":false,"status":0}
```

## 8. 留给实施者

- 内嵌网页的样式；NimBLE 的具体 UUID 值；JSON 源生成的细节。
- protocomm GATT 特征的查找：照 `esp_prov` 的做法，读 0x2901 用户描述符，按名字匹配；每次通信都是先带响应地写入，再读取结果。
- Fantec 的主题和动画代码可以挑着搬（MIT，同一作者）。

## 9. 风险与首板验证

- **服务里用 BLE**：WinRT 蓝牙 API 在 session 0 的 LocalSystem 服务里能不能用，需要实测。如果不能用，就把 BLE 兜底挪到用户会话里的辅助进程。
- **校准**：§5.3 的系数是按手册算的，要用功率计校核。电量系数按手册算出 4936 脉冲/kWh；ESPHome 用的值换算后可能对不上（评审提出，置信度低），首板要单独核对。
- **配网兼容性**：用 security 0 时，乐鑫官方手机 App 要在设置里关掉加密才能连。
- **NimBLE 重新初始化**：配网结束靠重启进入正常模式，所以不存在协议栈重复初始化的问题。
