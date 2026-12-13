# 固件说明

ESP32-C3 固件，工程在 `firmware/`，基于 ESP-IDF v5.5.4。设计依据见 `docs/superpowers/specs/2026-12-13-firmware-host-design.md`。

## 编译

```powershell
pwsh firmware/build.ps1            # 编译
pwsh firmware/build.ps1 menuconfig # 改引脚、接口、系数
pwsh firmware/build.ps1 size       # 看占用
pwsh firmware/test_host/run.ps1    # PC 端单元测试（MSVC + Unity）
pwsh firmware/test_host/build_variant.ps1  # 编译检查 SPI + CF1 配置
```

**第一次烧录**（上板前用烧录座，或上板后经 H3 串口：按住 SW1 再上电）：烧完整的 `bootloader + 分区表 + otadata + app`。命令是 `idf.py build` 结尾打印的那条 esptool 命令。**bootloader 不能通过 OTA 升级**，回滚功能靠它，所以必须用本工程编出来的 bootloader。

`sdkconfig` 不入库，由 `sdkconfig.defaults` 生成。改了 defaults 以后，先删掉 `firmware/sdkconfig` 再编译。

## 引脚与参数（menuconfig → PowerTap）

| 项 | 默认值 |
|---|---|
| H 桥 IN1 / IN2 | GPIO6 / GPIO7；线圈接反时勾选 “Swap IN1/IN2” |
| 按钮 | GPIO9（兼 BOOT，板上有 10 kΩ 上拉），低电平有效。上电或复位瞬间按住会进入下载模式 |
| BL0942 CF1 | -1（不接）。接上后作为硬件过流输入 |
| BL0942 接口 | UART1：RX=GPIO4，TX=GPIO5，4800 bps；也可以选 SPI |
| 校准系数 | 电压 14652.9 LSB/V，电流 251213 LSB/A，功率 575.1 LSB/W，每个 CF 脉冲 729.3 J（按手册算出，**需用功率计校核**） |
| 软件过流 | 16.0 A；CF1 硬件阈值是它的 125 %，合闸后 1 s 内忽略 CF1 |
| OTA 确认超时 | 600 s |
| 配网超时 | 600 s（有旧配置时才生效） |
| mDNS 主机名 | `powertap` → `powertap.local` |

## 省电

- CPU 默认 80 MHz，开启动态调频，空闲时降到 40 MHz。
- WiFi 用 modem sleep（`WIFI_PS_MIN_MODEM`）。
- BLE 广播间隔约 1 s。
- 不开自动 light sleep：它会停掉 BL0942 的 UART，而且 BLE 要靠 32 kHz 晶振才能睡，板上没有这颗晶振。

## 运行模式

```
上电 → 继电器两路拉低 → 按上电策略打一个脉冲（状态确定）→ 按钮、测量启动
     → 没有 WiFi 配置，或者有配网请求？
          是 → 配网模式（wifi_provisioning，BLE，security 0，设备名 PowerTap-XXXX）
          否 → 正常模式（WiFi STA + HTTP/WS + BLE GATT + OTA 自检）
```

- **配网模式**：进入时不清除旧配置。新配置连接成功后，等 5 s 再重启。有旧配置时 10 分钟超时，超时后回到正常模式。可以用乐鑫的 `esp_prov.py --transport ble --sec_ver 0`，或者手机 App “ESP BLE Provisioning”（要在设置里关掉加密）。
- **进入配网的方式**：按钮长按 10 s、`POST /api/provision`、BLE 命令 1。
- 连不上路由器时留在正常模式，按退避时间不断重连，最长 30 s 一次；BLE 照常可用。

## 局域网接口（不鉴权，明文）

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/` | 网页：实时读数、通断、上电策略、电量清零、上传固件 |
| GET | `/api/info` | `fw idf mac ble host ip uptime_ms reset_reason ota_state partition power_on rssi` |
| GET | `/api/state` | 一次快照，字段同 WebSocket |
| GET | `/ws` | 每 400 ms 推一条 JSON：`seq uptime_ms valid v i i_fast p s pf hz wh temp rssi relay oc creep rev status` |
| POST | `/api/relay` | `{"on":true}` |
| POST | `/api/config` | `{"power_on":"last"\|"off"\|"on"}` |
| POST | `/api/energy/reset` | 电量清零 |
| POST | `/api/provision` | 进入配网模式（重启） |
| POST | `/api/ota` | 请求体是 `build/powertap.bin` 的原始内容 |

命令行升级：

```powershell
curl.exe --data-binary "@firmware/build/powertap.bin" http://powertap.local/api/ota
```

## BLE（正常模式）

服务 UUID `8f1a0001-5f5e-4c2a-9b1e-50574e544150`，广播名 `PowerTap`，不配对，只允许 1 个连接。

| 特征 | UUID 第 2 段 | 属性 | 内容 |
|---|---|---|---|
| Sample | `0002` | read、notify | 56 字节小端结构体：ver, flags, rsv16, seq, uptime_s, V, I, I_fast, P, S, PF, Hz（以上 f32）, Wh（f64）, temp（f32）, rssi（i8）, status_lo, rsv16 |
| Relay | `0003` | read、write、notify | 1 字节：0 断开，1 闭合 |
| Command | `0004` | write | `01` 进入配网；`02` 电量清零；`03 xx` 设置上电策略（0 恢复上次 / 1 断开 / 2 闭合） |
| Info | `0005` | read | JSON，同 `/api/info` |

Sample 的 flags 位：bit0 有效，bit1 继电器闭合，bit2 过流，bit3 空载，bit4 功率反向。

## OTA 与回滚

1. 新固件写入另一个槽位后重启，进入待验证状态。
2. 下面三条全部满足时确认新固件：BL0942 读成功 3 次；拿到 IP；收到任意一次局域网 HTTP 或 WS 请求（PC 服务或浏览器都算）。
3. 600 s 内没满足就主动回滚。新固件崩溃重启，也会由 bootloader 自动回滚。
4. `/api/info` 的 `ota_state` 字段：`pending` 表示待确认，`valid` 表示已确认。

## 继电器与保护

- 线圈脉冲 100 ms，两次动作之间至少隔 100 ms。所有命令进同一个队列，由一个任务串行执行。先拉低再拉高，IN1 和 IN2 绝不会同时为高。
- 上电策略默认“恢复上次状态”，存在 NVS。
- 过流跳闸后，NVS 里的状态写成“断开”，所以重启不会合上过载的负载。手动合闸时清除跳闸标志。
- 线圈动作的 100 ms 内暂停 WebSocket 和 BLE 推送。

## 代码结构

| 文件 | 内容 | 测试 |
|---|---|---|
| `bl0942_proto.c` | 帧、校验、全参数包、单位换算 | `test_bl0942.c` |
| `energy.c` | CF_CNT 回绕、芯片复位处理 | `test_energy.c` |
| `relay_logic.c` | 脉冲序列、上电策略 | `test_relay.c` |
| `meter_logic.c` | 视在功率、功率因数、过流判定 | `test_meter.c` |
| `sample_codec.c` | JSON 与 BLE 二进制格式 | `test_codec.c` |
| `bl0942.c` | UART/SPI 收发 | 需硬件 |
| `relay.c` `button.c` `meter.c` `settings.c` | 驱动、任务、NVS | 需硬件 |
| `netmgr.c` `prov.c` `api_http.c` `ble_svc.c` `ota_guard.c` | 网络、配网、接口、BLE、回滚 | 需硬件 |

NVS 命名空间是 `pt`，键为 `pwr_on relay e_mwh prov_req`。**键只增不改**，保证回滚后旧固件还能读。
