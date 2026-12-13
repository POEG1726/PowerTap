# PowerTap 固件与上位机实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 实现设计文档描述的 ESP32-C3 固件（测量、继电器、配网、HTTP/WS、BLE、OTA 回滚），以及 Windows 上位机（服务写共享内存，WinUI 3 窗口负责配网）。

**Architecture:**
- 固件是 ESP-IDF 工程。纯逻辑写成不依赖 IDF 的 C 模块，用 MSVC 加 Unity 在 PC 上做单元测试；硬件相关的部分只要求能编译通过。
- 上位机是 .NET 10 解决方案，分为 Contracts、Device、Service、App 四个项目。纯逻辑用 xUnit 测试。

**Tech Stack:**
- 固件：ESP-IDF v5.5.4（`C:\Espressif\v5.5.4\esp-idf`，激活脚本 `C:\Espressif\tools\Microsoft.v5.5.4.PowerShell_profile.ps1`）、NimBLE、wifi_provisioning、esp_http_server、`espressif/mdns`。
- 上位机：.NET SDK 10.0.404、Microsoft.WindowsAppSDK.WinUI 2.7.0、Google.Protobuf、xUnit。

**Spec:** `docs/superpowers/specs/2026-12-13-firmware-host-design.md`

## Global Constraints

- 硬件约束以 AGENTS.md 为准：线圈脉冲 100 ms；H 桥两路不能同时为高；上电要把继电器驱动到确定状态；固件必须有 OTA 回滚。
- 不用 eFuse，不加密：不开安全启动，不加密 flash，配网用 protocomm security 0，HTTP 明文。
- 引脚默认值：UART1 RX=GPIO4、TX=GPIO5；H 桥 IN1=GPIO6、IN2=GPIO7；按钮 GPIO10（低电平有效）；CF1=GPIO3（可选，-1 表示不接）。全部可在 Kconfig 修改。
- 校准系数默认值：电压 14652.9 LSB/V；电流 251213 LSB/A；功率 575.1 LSB/W；每个 CF 脉冲 729.3 J。
- 共享内存名 `Global\PowerTap`（不提供事件对象），大小 4096 字节，magic 0x50415450，version 1。
- 上位机：`net10.0-windows10.0.26100.0`，最低系统版本 10.0.17763.0，win-x64，AOT 编译；`TreatWarningsAsErrors`、`Nullable`、`InvariantGlobalization` 照 Fantec 的 `Directory.Build.props`。
- 文档用中文。代码标识符用英文。App 界面用中文。
- 不提交 git（用户没有要求）。

## Review Focus

1. **BL0942 收到半包、错位包或校验错**：丢弃这一包，计数加 1，不更新读数，不触发过流。→ Task F2 测试 `test_packet_bad_checksum_rejected` 和 `test_packet_wrong_head_rejected`。
2. **CF_CNT 24 位回绕、BL0942 复位后计数器归零**：电量不能倒退，也不能出现巨大的跳变。→ Task F2 测试 `test_energy_wraps_24bit` 和 `test_energy_counter_reset_ignored`。
3. **继电器上一次动作还没结束，又来了新命令**（按钮、HTTP、BLE 同时到达）：所有命令串行执行，两次动作至少间隔 100 ms，永远不会两路同时为高。→ Task F3 测试 `test_back_to_back_commands_serialized`。
4. **共享内存读取方在写入中途读**：读取方能检测到，并重读。→ Task H1 测试 `Reader_retries_when_seq_odd` 和 `Reader_detects_torn_write`。
5. **局域网和 BLE 都断开**：共享内存标记离线、数据过期（stale），读数保留最后一次的值，不清零。→ Task H5 测试 `Stale_flag_set_after_3s_without_samples`。

---

## 文件结构

```
firmware/
  CMakeLists.txt  sdkconfig.defaults  partitions.csv
  main/
    CMakeLists.txt  idf_component.yml  Kconfig.projbuild
    app_main.c            启动顺序、模式选择
    board.h               从 Kconfig 取引脚
    bl0942_proto.[ch]     纯 C：组帧、校验、解析全参数包、单位换算
    energy.[ch]           纯 C：CF_CNT 增量累加
    relay_logic.[ch]      纯 C：继电器命令队列、互锁、上电策略
    meter_logic.[ch]      纯 C：视在功率、功率因数、过流判定
    sample_codec.[ch]     纯 C：BLE 56 字节样本编码、JSON 格式化
    bl0942.[ch]           IDF：UART/SPI 收发
    relay.[ch]            IDF：GPIO 和任务
    button.[ch]           IDF：按钮消抖、长按
    meter.[ch]            IDF：采样任务、NVS 持久化、发布样本
    settings.[ch]         IDF：NVS 读写（上电策略、继电器状态、电量）
    netmgr.[ch]           IDF：WiFi STA、mDNS、模式标志
    prov.[ch]             IDF：wifi_provisioning 封装
    api_http.[ch]         IDF：REST、WS、网页、OTA
    ble_svc.[ch]          IDF：正常模式 GATT 服务
    ota_guard.[ch]        IDF：自检和回滚确认
    web/index.html        内嵌网页
  test_host/
    CMakeLists.txt  test_main.c  test_*.c
host/
  PowerTap.slnx  Directory.Build.props  global.json
  include/powertap_shm.h
  examples/read_shm.py  examples/ReadShm.cs
  src/PowerTap.Contracts/   ShmLayout.cs ShmWriter.cs ShmReader.cs DeviceSample.cs JsonContext.cs PipeMessages.cs
  src/PowerTap.Device/      SampleJson.cs BleSampleDecoder.cs LanClient.cs BleDataClient.cs
                            Protocomm/ (Protos/*.proto, IProtocommTransport.cs, ProvisioningClient.cs, BleProtocommTransport.cs)
  src/PowerTap.Service/     Program.cs LinkManager.cs ShmPublisher.cs PipeServer.cs DeviceStore.cs
  src/PowerTap.App/         App.xaml MainWindow.xaml Views/{HomePage,ProvisionPage,AboutPage} Services/{ShmPoller,ServicePipe}
  tests/PowerTap.Tests/
```

---

## 固件

### Task F1：工程骨架和 PC 端测试框架

**Files:**
- Create：`firmware/CMakeLists.txt`、`firmware/sdkconfig.defaults`、`firmware/partitions.csv`、`firmware/main/{CMakeLists.txt,idf_component.yml,Kconfig.projbuild,app_main.c,board.h}`、`firmware/test_host/{CMakeLists.txt,test_main.c}`、`firmware/build.ps1`

**Interfaces:**
- Produces（Kconfig 符号，后续任务都用）：
  - 引脚：`CONFIG_PT_PIN_RELAY_IN1`(6)、`CONFIG_PT_PIN_RELAY_IN2`(7)、`CONFIG_PT_PIN_BUTTON`(10)、`CONFIG_PT_PIN_CF1`(-1)。
  - BL0942 接口：`CONFIG_PT_BL0942_UART` 或 `CONFIG_PT_BL0942_SPI`。UART 用 `CONFIG_PT_BL0942_UART_NUM`(1)、`..._RX`(4)、`..._TX`(5)、`CONFIG_PT_BL0942_BAUD`(4800)。SPI 用 `..._SCLK`、`..._MOSI`、`..._MISO`、`..._CS`。
  - 校准系数：`CONFIG_PT_COEF_V_X10`(146529)、`CONFIG_PT_COEF_I`(251213)、`CONFIG_PT_COEF_P_X10`(5751)、`CONFIG_PT_COEF_J_PER_CF_X10`(7293)。Kconfig 没有浮点类型，所以用放大 10 倍的整数。
  - 其他：`CONFIG_PT_OVERCURRENT_DA`(160，单位 0.1 A)、`CONFIG_PT_OTA_CONFIRM_TIMEOUT_S`(600)、`CONFIG_PT_HOSTNAME`("powertap")。
  - `board.h` 把以上符号转成 `PT_*` 宏，系数转成 float。

- [ ] **Step 1：写分区表和 sdkconfig.defaults**
  - 分区：nvs 0x6000、otadata 0x2000、phy_init 0x1000、ota_0 0x1E0000、ota_1 0x1E0000。
  - 打开：BT、NimBLE、`CONFIG_BT_NIMBLE_MAX_CONNECTIONS=1`、`CONFIG_BT_NIMBLE_ATT_PREFERRED_MTU=256`、`CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE`、`CONFIG_HTTPD_WS_SUPPORT`、`CONFIG_ESPTOOLPY_FLASHSIZE_4MB`、`CONFIG_PARTITION_TABLE_CUSTOM`。
- [ ] **Step 2：写 `firmware/build.ps1`**：激活 IDF，然后 `idf.py set-target esp32c3`（只在没有 sdkconfig 时执行），再 `idf.py build`。
- [ ] **Step 3：`app_main.c` 只打印版本号。** 运行 `pwsh firmware/build.ps1`，预期输出 `Project build complete`。
- [ ] **Step 4：搭 PC 端测试**
  - `test_host/CMakeLists.txt` 编译 `$ENV{IDF_PATH}/components/unity/unity/src/unity.c`，加上 `main/` 里的纯 C 模块，生成 `pt_tests.exe`。
  - 编译环境：MSVC（VS 2022 vcvars64）加 IDF 自带的 cmake 和 ninja。
  - `firmware/test_host/run.ps1` 负责配置、编译、运行。空测试集预期输出 `0 Tests 0 Failures`。

### Task F2：BL0942 协议和电量累加（纯 C）

**Files:**
- Create：`main/bl0942_proto.[ch]`、`main/energy.[ch]`、`test_host/test_bl0942.c`、`test_host/test_energy.c`

**Interfaces:**
```c
typedef struct { float v_per_lsb_inv, i_per_lsb_inv, p_per_lsb_inv, j_per_cf; } bl0942_coef_t; // 存的是 LSB/单位
typedef struct { uint32_t i_rms, v_rms, i_fast_rms; int32_t watt; uint32_t cf_cnt; uint16_t freq; uint16_t status; } bl0942_raw_t;
typedef struct { float v, i, i_fast, p, hz; uint16_t status; } bl0942_values_t;
#define BL0942_PACKET_LEN 23
uint8_t bl0942_checksum(const uint8_t *bytes, size_t n);           // (sum) & 0xFF 取反
void    bl0942_build_read(uint8_t addr, uint8_t reg, uint8_t out[2]);   // 0x58|addr, reg
void    bl0942_build_write(uint8_t addr, uint8_t reg, uint32_t val, uint8_t out[6]); // 0xA8|addr
bool    bl0942_parse_packet(uint8_t addr, const uint8_t pkt[23], bl0942_raw_t *out);
void    bl0942_convert(const bl0942_raw_t *raw, const bl0942_coef_t *c, bl0942_values_t *out);
typedef struct { bool have_last; uint32_t last_cnt; double wh; } energy_acc_t;
void    energy_init(energy_acc_t *e, double wh_start);
void    energy_feed(energy_acc_t *e, uint32_t cf_cnt, float j_per_cf);   // 24 位回绕
```

- [ ] **Step 1：写失败测试**
  - `test_checksum_matches_datasheet`：`bl0942_checksum` 作用于 `{0x58,0xAA, 21 个数据字节...}` 时，结果等于 (总和 & 0xFF) 取反。用一组手算的 23 字节样例包。
  - `test_packet_parses_fields`：样例包解析出 v_rms=0x0D2B1C、watt=-3 等字段。
  - `test_packet_bad_checksum_rejected`、`test_packet_wrong_head_rejected`（首字节不是 0x55）：都返回 false。
  - `test_convert_230v`：v_rms=230×14652.9 → v≈230.0（误差 0.05）；freq=20000 → hz=50.0；watt=575 → p≈1.0。
  - `test_energy_wraps_24bit`：0xFFFFF0 → 0x000010，增量为 32 个脉冲。
  - `test_energy_counter_reset_ignored`：计数从 5000 掉到 3，而且 (0x1000000-5000+3) 超过 0x800000，判定为芯片复位：只重设基准，电量不变。
  - `test_energy_first_sample_sets_baseline`：第一次喂入不累加。
- [ ] **Step 2：运行 `run.ps1`**，预期编译失败或链接失败。
- [ ] **Step 3：实现。** 包格式照手册 §3.2.6：校验和覆盖读命令字节 `0x58|addr`，然后从 `0x55` 头开始，一直到 STATUS 之后的填充字节。WATT 是 24 位，要做符号扩展。
- [ ] **Step 4：运行 `run.ps1`**，预期全部通过。

### Task F3：继电器逻辑（纯 C）和 GPIO 驱动

**Files:**
- Create：`main/relay_logic.[ch]`、`main/relay.[ch]`、`test_host/test_relay.c`

**Interfaces:**
```c
typedef enum { PT_POWER_ON_LAST = 0, PT_POWER_ON_OFF = 1, PT_POWER_ON_ON = 2 } pt_power_on_t;
typedef struct { bool in1, in2; uint32_t hold_ms; } relay_step_t;   // 一步 = 两个引脚的电平 + 保持时间
// 为把继电器驱动到 target 生成步骤序列，返回步骤数（最多 3 步）：
// {0,0,0} → {1,0,100} 或 {0,1,100} → {0,0,100}（最后一步同时保证两次动作的最小间隔）
int  relay_plan(bool target, relay_step_t out[3]);
bool relay_boot_target(pt_power_on_t policy, bool saved_state);
// IDF 层：
esp_err_t relay_init(pt_power_on_t policy, bool saved_state);   // 立即拉低两路，然后排队执行上电目标
esp_err_t relay_set(bool on, const char *source);               // 放进队列，由单个任务串行执行
bool      relay_get(void);
void      relay_set_callback(void (*cb)(bool on, void *ctx), void *ctx);
bool      relay_busy(void);                                     // 线圈通电期间为真，射频推送据此暂停
```

- [ ] **Step 1：写失败测试**
  - `test_plan_never_both_high`：对 target 为 true 和 false 两种情况，所有步骤都不满足 in1&&in2。
  - `test_plan_pulse_100ms`：中间一步 hold_ms==100。
  - `test_plan_ends_idle`：最后一步是 {0,0}。
  - `test_boot_target_policies`：三种策略分别与 saved 组合，结果正确。
  - `test_back_to_back_commands_serialized`：连续调用 relay_plan 两次，把步骤拼起来：两次脉冲之间至少有 100 ms 的 {0,0}。
- [ ] **Step 2：运行**，预期失败。
- [ ] **Step 3：实现 relay_logic；relay.c** 用 FreeRTOS 队列加一个任务，按步骤 `gpio_set_level`，然后 `vTaskDelay`。初始化时先 `gpio_set_level(...,0)`，再配置成输出。状态改变后写 NVS（通过 Task F4 的 `settings_save_relay`）。
- [ ] **Step 4：`run.ps1` 和 `build.ps1` 都通过。**

### Task F4：测量逻辑、设置存储、按钮、采样任务

**Files:**
- Create：`main/meter_logic.[ch]`、`main/settings.[ch]`、`main/button.[ch]`、`main/meter.[ch]`、`test_host/test_meter.c`

**Interfaces:**
```c
typedef struct {
    uint32_t seq; uint64_t uptime_ms; float v, i, i_fast, p, s, pf, hz, temp_c; double wh;
    bool relay_on, overcurrent, creep, reverse; uint16_t status; bool valid;
} pt_sample_t;
void meter_derive(const bl0942_values_t *in, pt_sample_t *out);   // 计算 s=v*i、pf=p/s（s<0.5 VA 时 pf=0）、creep 和 reverse 标志
typedef struct { uint8_t over_count; uint16_t limit_da; } oc_detector_t;
bool oc_feed(oc_detector_t *d, float amps);                       // |I| 超过阈值连续 2 次时返回 true
// settings.c（NVS 命名空间 "pt"）
pt_power_on_t settings_power_on(void); void settings_set_power_on(pt_power_on_t);
bool settings_relay(void); void settings_save_relay(bool);
double settings_energy_wh(void); void settings_save_energy_wh(double);
// meter.c
esp_err_t meter_start(void);                                      // 每 400 ms 采样一次
bool meter_latest(pt_sample_t *out);
void meter_subscribe(void (*cb)(const pt_sample_t *, void *), void *ctx);  // 最多 4 个订阅者
esp_err_t meter_reset_energy(void);
uint32_t meter_good_reads(void);                                  // 给 ota_guard 用
// button.c
esp_err_t button_start(void);                                     // 短按切换继电器；长按 10 s 调 netmgr_enter_provisioning()
```

- [ ] **Step 1：写失败测试**
  - `test_derive_pf`：v=230、i=0.5、p=103.5 → s=115、pf=0.9。
  - `test_derive_pf_zero_when_no_load`。
  - `test_derive_reverse_flag`：p<0 → reverse=true，p 取绝对值。
  - `test_oc_requires_two_consecutive`：16.5、15、16.5 → 不触发；再来一个 16.5 → 触发。
- [ ] **Step 2–4：实现并验证**（`run.ps1`、`build.ps1`）。
  - meter.c 的流程：发读包命令，读 23 字节，超时 100 ms，然后 parse → convert → derive → energy_feed。
  - 读数据前的初始化：写 USR_WRPROT=0x55；MODE 设 CF_EN、CF_CNT_ADD_SEL、RMS 刷新 400 ms，`AC_FREQ_SEL` 按测得的 FREQ 设置；如果配置了 CF1，再设 OT_FUNX 的 CF1=O_C，并按过流阈值设 I_FAST_RMS_TH。
  - 电量满足以下任一条件时存一次：比上次存的值多 10 Wh；距上次存超过 10 分钟。
  - 过流时调用 `relay_set(false,"oc")`，并锁定 overcurrent 标志，直到用户手动闭合为止。
  - 芯片温度用 `temperature_sensor` 驱动读取。
  - 订阅者收到回调时，如果 `relay_busy()` 为真，由订阅者自行决定是否跳过推送。

### Task F5：网络、配网、模式切换

**Files:**
- Create：`main/netmgr.[ch]`、`main/prov.[ch]`；Modify：`main/app_main.c`、`main/idf_component.yml`（加 `espressif/mdns: "^1"`）

**Interfaces:**
```c
typedef enum { PT_MODE_NORMAL, PT_MODE_PROVISIONING } pt_mode_t;
pt_mode_t netmgr_boot_mode(void);         // 没有凭据，或者设置了 NVS 标志 "prov_req"，就进入配网模式
esp_err_t netmgr_start_sta(void);         // 正常模式：STA，自动重连（退避时间最长 30 s），mDNS 主机名 CONFIG_PT_HOSTNAME，服务 _powertap._tcp:80
void      netmgr_enter_provisioning(void);  // 只设置 prov_req 标志然后重启，不清旧凭据
bool      netmgr_has_ip(void); void netmgr_ip_str(char out[16]); int netmgr_rssi(void);
esp_err_t prov_run(void);                 // 配网模式：wifi_prov_mgr、BLE、security 0，设备名 "PowerTap-%02X%02X"（MAC 最后两个字节）；10 分钟超时，有旧凭据就回正常模式（设计文档 §5.5.1）
                                          // 自定义端点 "powertap-info" 返回 JSON {mac, ble, host, fw}；成功后清除 prov_req 标志并重启
```

- [ ] **Step 1：实现。** 参照 IDF 示例 `examples/provisioning/wifi_prov_mgr/main/app_main.c`：
  - scheme 用 `wifi_prov_scheme_ble`，事件处理用 `WIFI_PROV_SCHEME_BLE_EVENT_HANDLER_FREE_BTDM`。
  - 收到 `WIFI_PROV_CRED_SUCCESS` 后等 2 s，让手机或 PC 读到成功状态，再重启。
  - 配网失败时调用 `wifi_prov_mgr_reset_sm_state_on_failure()`，可以重试。
- [ ] **Step 2：`app_main` 的启动顺序**：
  1. NVS 初始化
  2. settings
  3. relay_init（必须最先，保证继电器状态确定）
  4. button
  5. meter
  6. 选择模式：配网模式调 `prov_run`；正常模式依次调 `netmgr_start_sta`、`api_http_start`、`ble_svc_start`、`ota_guard_start`
- [ ] **Step 3：`build.ps1` 通过。**

### Task F6：HTTP、WebSocket、网页、OTA 回滚

**Files:**
- Create：`main/api_http.[ch]`、`main/ota_guard.[ch]`、`main/sample_codec.[ch]`、`main/web/index.html`、`test_host/test_codec.c`

**Interfaces:**
```c
int  sample_to_json(const pt_sample_t *s, char *buf, size_t n);     // 字段名照设计文档 §7.3，返回长度，buf 太小返回 -1
#define PT_BLE_SAMPLE_LEN 56
void sample_to_ble(const pt_sample_t *s, int8_t rssi, uint8_t out[56]); // 布局照设计文档 §7.2
esp_err_t api_http_start(void);
void ota_guard_start(void);   // 新固件处于待验证状态时：满足 good_reads>=3、有 IP、收到局域网请求三个条件后确认；超时则重启
void ota_guard_note_lan_request(void);  // HTTP/WS 处理函数每次调用
```

- [ ] **Step 1：写失败测试**
  - `test_json_fields`：输出里包含 `"v":230.1`、`"relay":true`、`"pf":0.92`。
  - `test_json_small_buffer`：返回 -1。
  - `test_ble_layout`：偏移 0 是 ver=1；偏移 4 是 seq（小端）；偏移 12 是 V（float）；偏移 40 是 wh（double）；总长 56。

  ble 偏移表（字节）：ver 0、flags 1、rsv 2、seq 4、uptime_s 8、V 12、I 16、I_fast 20、P 24、S 28、PF 32、Hz 36、Wh 40、temp 48、rssi 52、status_lo 53、rsv 54。
- [ ] **Step 2–3：实现**
  - 路由照设计文档 §5.6。
  - WS：`/ws` 握手后记下 fd，在 meter 订阅者回调里对每个 fd 调用 `httpd_queue_work`，再在其中调 `httpd_ws_send_frame_async`，发送失败就删掉这个 fd；`relay_busy()` 为真时跳过这一帧。
  - OTA：循环 `httpd_req_recv`，写入 `esp_ota_write`；结束后 `esp_ota_end`，再 `esp_ota_set_boot_partition`，回复 200，1 s 后重启。
  - 网页：用 `EMBED_TXTFILES` 嵌入。页面上有实时读数（WS）、通断按钮、上电策略下拉框、固件上传（`fetch('/api/ota',{method:'POST',body:file})`）。
- [ ] **Step 4：`run.ps1` 和 `build.ps1` 都通过。**

### Task F7：正常模式 BLE GATT

**Files:**
- Create：`main/ble_svc.[ch]`

**Interfaces:**
- 服务 UUID：`8f1a0001-5f5e-4c2a-9b1e-50574e544150`。特征 Sample `...0002`、Relay `...0003`、Command `...0004`、Info `...0005`，只有最后 16 位不同。
- `esp_err_t ble_svc_start(void);`，广播名 `PowerTap`，广播包里带 128 位服务 UUID。
- 命令编码照设计文档 §5.7。

- [ ] **Step 1：实现。** 参照 `examples/bluetooth/nimble/bleprph`。meter 每次回调时，如果已订阅且 `!relay_busy()`，就调 `ble_gatts_notify_custom`。继电器变化时通知 Relay 特征。断开连接后重新广播。
- [ ] **Step 2：`build.ps1` 通过**，并记录 `idf.py size` 的结果：app 小于 1.9 MB，并且 DRAM 有余量。

---

## 上位机

### Task H1：解决方案骨架和共享内存

**Files:**
- Create：`host/{PowerTap.slnx,Directory.Build.props,global.json}`、`host/include/powertap_shm.h`、`host/src/PowerTap.Contracts/{PowerTap.Contracts.csproj,ShmLayout.cs,ShmWriter.cs,ShmReader.cs,DeviceSample.cs}`、`host/tests/PowerTap.Tests/{PowerTap.Tests.csproj,ShmTests.cs}`

**Interfaces:**
```csharp
[StructLayout(LayoutKind.Sequential, Pack = 8)] public struct ShmHeader { uint Magic; ushort Version; ushort HeaderSize; uint TotalSize; uint Seq; ulong UpdateCount; } // 24 字节
[StructLayout(LayoutKind.Sequential, Pack = 8)] public unsafe struct ShmData { long PcTimeUnixMs; ulong DeviceUptimeMs; uint DeviceSeq; uint Flags;
  double VoltageV, CurrentA, CurrentFastA, PowerW, ApparentVa, PowerFactor, FrequencyHz, EnergyWh, ChipTempC; int RssiDbm; uint StatusRaw;
  fixed byte FwVersion[32]; fixed byte Ip[16]; fixed byte Mac[6]; fixed byte BleAddr[6]; }
[Flags] public enum ShmFlags : uint { Online=1, LinkLan=2, LinkBle=4, RelayOn=8, Overcurrent=16, NoLoad=32, Reverse=64, Stale=128 }
public static class ShmNames { public const string Map = @"Global\PowerTap"; public const int Size = 4096; }
public sealed class ShmWriter : IDisposable { public ShmWriter(string mapName, bool restrictToSystemWrite); public void Write(in ShmData d); }
public sealed class ShmReader : IDisposable { public static ShmReader? TryOpen(string mapName); public bool TryRead(out ShmData d, int maxRetries = 8); }
public sealed record DeviceSample(...);  // 字段与 pt_sample_t 一致，外加 Link（enum Lan/Ble）和 Rssi
```

- [ ] **Step 1：写失败测试**（测试里用 `Local\PowerTapTest-{guid}`）：
  - `Layout_offsets_match_c_header`：`sizeof(ShmHeader)==24`；`Marshal.OffsetOf<ShmData>("VoltageV")==24`；`sizeof(ShmData)==168`。
  - `Write_then_read_roundtrip`。
  - `Reader_retries_when_seq_odd`：手动把 seq 设成奇数 → TryRead 返回 false；改回偶数后返回 true。
  - `Reader_detects_torn_write`：读取期间 seq 改变 → 重读。读取方提供内部测试钩子来模拟。
  - `Header_magic_and_version`。
- [ ] **Step 2：`dotnet test host/PowerTap.slnx`**，预期失败。
- [ ] **Step 3：实现**
  - 用 `MemoryMappedFile.CreateOrOpen` 创建共享内存。
  - 如果 `restrictToSystemWrite` 为真，用 `CreateFileMapping` P/Invoke，配上 SDDL `D:(A;;GA;;;SY)(A;;GR;;;WD)S:(ML;;NW;;;LW)`。
  - seq 用 `Volatile.Write`；用 `Interlocked.MemoryBarrier` 保证读写顺序。
  - C 头文件按设计文档 §7.1 写，并用 `static_assert` 检查大小。
- [ ] **Step 4：测试通过。**

### Task H2：设备数据解析

**Files:**
- Create：`host/src/PowerTap.Device/{PowerTap.Device.csproj,SampleJson.cs,BleSampleDecoder.cs,DeviceInfo.cs,JsonContext.cs}`、`tests/.../DecodeTests.cs`

**Interfaces:**
```csharp
public static class SampleJson { public static DeviceSample Parse(ReadOnlySpan<byte> utf8); }   // 用 System.Text.Json 源生成
public static class BleSampleDecoder { public const int Length = 56; public static DeviceSample Decode(ReadOnlySpan<byte> b); }
public sealed record DeviceInfo(string Fw, string Mac, string Ble, string Host, string Ip, long UptimeMs, string ResetReason, string OtaState);
```

- [ ] **Step 1：写失败测试**：
  - `Json_parses_spec_example`：用设计文档 §7.3 的示例，v=230.1，relay=true。
  - `Ble_decodes_layout`：按 F6 的偏移表手工拼一个 56 字节缓冲区。
  - `Ble_rejects_wrong_length_or_version`：抛出 `FormatException`。
- [ ] **Step 2–4：实现并验证。**

### Task H3：protocomm 配网客户端（与传输层无关）

**Files:**
- Create：`host/src/PowerTap.Device/Protocomm/Protos/{constants,session,sec0,wifi_constants,wifi_config,wifi_scan}.proto`（从 IDF 复制，保留许可证头）、`IProtocommTransport.cs`、`ProvisioningClient.cs`、`tests/.../ProtocommTests.cs`

**Interfaces:**
```csharp
public interface IProtocommTransport { Task<byte[]> SendAsync(string endpoint, byte[] data, CancellationToken ct); }
public sealed record WifiNetwork(string Ssid, int Rssi, int AuthMode, byte[] Bssid, int Channel);
public enum ProvState { Connecting, Connected, Disconnected, ConnectionFailed }
public sealed record ProvStatus(ProvState State, string? FailReason, string? Ip);
public sealed class ProvisioningClient(IProtocommTransport t) {
  Task EstablishSessionAsync(CancellationToken ct);                       // "prov-session"，security 0
  Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct);        // "prov-scan"：先 start（阻塞），再 status，再分页 result，每页 4 条
  Task SendConfigAsync(string ssid, string pass, CancellationToken ct);  // "prov-config"：set，然后 apply
  Task<ProvStatus> GetStatusAsync(CancellationToken ct);
  Task<string> GetDeviceInfoJsonAsync(CancellationToken ct);              // 自定义端点 "powertap-info"，发送任意字节
}
```

- [ ] **Step 1：生成参考字节。** 用 IDF 的 Python 环境，加上 `components/protocomm/python` 和 `components/wifi_provisioning/python` 里已生成的 `*_pb2.py`，写 `host/tests/PowerTap.Tests/golden/make_golden.py`。它输出以下请求序列化后的十六进制，存到 `golden.json`：S0 会话命令、扫描 start（blocking=true，period_ms=120）、set_config（ssid="TestAP"，pass="password123"）、apply、get_status。
- [ ] **Step 2：写失败测试**：
  - `Session_request_matches_golden`：用假传输层录下发送的字节，与 golden 比较。
  - `SetConfig_and_apply_match_golden`。
  - `Status_failed_auth_maps_reason`：假传输层回复 sta_state=ConnectionFailed、fail_reason=AuthError → 得到 ProvState.ConnectionFailed，原因为 "AuthError"。
  - `Scan_pages_results`：假传输层报告 6 个结果 → 发出 2 次 result 请求（start 0 count 4，start 4 count 2）。
- [ ] **Step 3：实现。** 用 Grpc.Tools 只生成消息类（`GrpcServices="None"`）。如果 AOT 分析器报 Google.Protobuf 的警告，就在项目里压掉相应的 trim 警告并说明原因。
- [ ] **Step 4：测试通过。**

### Task H4：WinRT BLE 传输层和 BLE 数据客户端

**Files:**
- Create：`host/src/PowerTap.Device/Ble/{BleScanner.cs,BleProtocommTransport.cs,BleDataClient.cs,PowerTapUuids.cs}`

**Interfaces:**
```csharp
public sealed record BleCandidate(ulong Address, string Name, bool Provisioning);   // 名字以 "PowerTap-" 开头表示处于配网模式；名字为 "PowerTap" 表示正常模式
public static class BleScanner { Task<IReadOnlyList<BleCandidate>> ScanAsync(TimeSpan d, CancellationToken ct); }
public sealed class BleProtocommTransport : IProtocommTransport, IAsyncDisposable { static Task<BleProtocommTransport> ConnectAsync(ulong addr, CancellationToken ct); } // 读每个特征的 0x2901 描述符，按名字建映射；先带响应写入，再读取
public sealed class BleDataClient : IAsyncDisposable { static Task<BleDataClient> ConnectAsync(ulong addr, CancellationToken ct); event Action<DeviceSample>? Sample; Task RequestProvisioningAsync(CancellationToken ct); Task<DeviceInfo> ReadInfoAsync(CancellationToken ct); event Action? Disconnected; }
```

- [ ] **Step 1：实现。** 扫描用 `BluetoothLEAdvertisementWatcher`，主动扫描。连接用 `BluetoothLEDevice.FromBluetoothAddressAsync`，`GattSession.MaintainConnection=true`。配网服务 UUID 用 esp_prov 的默认值 `021a9004-0382-4aea-bff4-6b3f1c5adfb4`；同时以广播包里的服务 UUID 为准。
- [ ] **Step 2：`dotnet build -c Release` 通过**（这一层没有硬件就测不了，首板时再验证）。

### Task H5：服务

**Files:**
- Create：`host/src/PowerTap.Service/{PowerTap.Service.csproj,Program.cs,LinkManager.cs,ShmPublisher.cs,PipeServer.cs,DeviceStore.cs,LanClient.cs}`、`host/src/PowerTap.Contracts/PipeMessages.cs`、`tests/.../LinkManagerTests.cs`、`tests/.../PublisherTests.cs`

**Interfaces:**
```csharp
public interface ISampleSource : IAsyncDisposable { event Action<DeviceSample>? Sample; event Action? Lost; LinkKind Kind { get; } }
public interface ISourceFactory { Task<ISampleSource?> TryLanAsync(CancellationToken ct); Task<ISampleSource?> TryBleAsync(CancellationToken ct); }
public sealed class LinkManager(ISourceFactory f, TimeProvider time) { Task RunAsync(CancellationToken ct); event Action<DeviceSample>? Sample; LinkKind? Current { get; } }
// 策略：先试局域网；失败时每 2 s 重试一次，连续失败 10 s 后改试 BLE；BLE 在线期间每 30 s 试一次局域网，通了就切回
public sealed class ShmPublisher(ShmWriter w, TimeProvider time) { void OnSample(DeviceSample s, DeviceInfo? info); void Tick(); } // Tick 每秒调一次：超过 3 s 没有新样本就清掉 Online 位、置上 Stale 位
public sealed record DeviceRecord(string? Host, string? Ip, string? Mac, ulong? BleAddress);  // 存在 %ProgramData%\PowerTap\device.json
// Pipe：\\.\pipe\PowerTap，每条消息是一行 JSON：{"cmd":"status"} | {"cmd":"bind","host":..,"mac":..,"ble":..} | {"cmd":"forget"} | {"cmd":"ble_release"}（5 分钟内不连 BLE）
```

- [ ] **Step 1：写失败测试**（用 `FakeTimeProvider` 和假工厂）：
  - `Uses_lan_when_available`。
  - `Falls_back_to_ble_after_10s_of_lan_failure`。
  - `Returns_to_lan_when_it_recovers`：BLE 在线时局域网恢复，30 s 内切回局域网。
  - `Stale_flag_set_after_3s_without_samples`：读数保留最后一次的值。
  - `Publisher_sets_link_flags`。
- [ ] **Step 2–4：实现并验证。**
  - `LanClient` 用 `ClientWebSocket` 连 `ws://{host}/ws`，每条消息交给 `SampleJson.Parse`。连上后 GET `/api/info` 一次，把结果更新到 DeviceStore。
  - `Program.cs` 照 Fantec：带 `--service` 参数时用 `ServiceBase` 运行，服务名 `PowerTap`；不带时以控制台方式运行，并改用 `Local\PowerTap`，方便开发调试。
  - 加 `--install` 和 `--uninstall` 参数，通过 sc.exe 安装为自动启动服务。

### Task H6：WinUI 3 窗口

**Files:**
- Create：`host/src/PowerTap.App/{PowerTap.App.csproj,App.xaml(.cs),MainWindow.xaml(.cs),app.manifest,Views/HomePage.xaml(.cs),Views/ProvisionPage.xaml(.cs),Views/AboutPage.xaml(.cs),Services/ShmPoller.cs,Services/ServicePipe.cs}`

**Interfaces:**
- 使用：`ShmReader`、`ProvisioningClient`、`BleScanner`、`BleProtocommTransport`、`BleDataClient.RequestProvisioningAsync`、Pipe 的 `bind` 命令。
- 外观：`NavigationView`，三页：首页、配网、关于。Mica 背景。照 Fantec 的 csproj 设置：WinUI、`WindowsPackageType=None`、自包含、`PublishAot=true`。

- [ ] **Step 1：首页**
  - 用 `DispatcherQueueTimer` 每 250 ms 调一次 `ShmReader.TryRead`，先试 `Global\PowerTap`，打不开再试 `Local\PowerTap`。
  - 顶部大字显示功率（W）；下面一排小卡片：电压、电流、功率因数、频率、累计电量、继电器（只读）、链路、信号强度、固件版本。
  - 读不到共享内存时显示“后台服务未运行”。
- [ ] **Step 2：配网页**，按四步走：
  1. 扫描设备。
  2. 处于正常模式的设备，提供“让它进入配网模式”按钮。
  3. 让设备扫描 WiFi，用户选网络、填密码。
  4. 发送配置，轮询状态。
  
  成功后把 `powertap-info` 的结果通过 pipe 发 `bind` 给服务。失败时显示原因，并允许重试。
- [ ] **Step 3：关于页**：版本号、共享内存名称、字段文档的路径。
- [ ] **Step 4：`dotnet publish host/src/PowerTap.App -c Release -r win-x64` 成功。**

### Task H7：示例和文档

**Files:**
- Create：`host/examples/read_shm.py`、`host/examples/ReadShm.cs`、`docs/shared-memory.md`、`docs/firmware.md`
- Modify：`README.md`、`HANDOFF.md`、`AGENTS.md`

- [ ] **Step 1：`read_shm.py`**：用 `mmap.mmap(-1, 4096, tagname="Global\\PowerTap", access=mmap.ACCESS_READ)` 加 `struct`，实现序号锁读取。可以在控制台模式的服务下实测（改用 `Local\PowerTap`）。
- [ ] **Step 2：写文档。** `shared-memory.md` 写字段表、flags、读取步骤；`firmware.md` 写编译、Kconfig、HTTP/BLE 接口、OTA 流程和回滚条件。
- [ ] **Step 3：更新 HANDOFF。** 列出所有“我的决定”和首板验证清单。
