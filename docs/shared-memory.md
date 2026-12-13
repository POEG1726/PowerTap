# PowerTap 共享内存接口（v1）

PowerTap 后台服务把设备的全部读数写进一块命名共享内存。任何程序（C、C#、Python……）都可以只读打开它。

- C 头文件：`host/include/powertap_shm.h`
- 示例：`host/examples/read_shm.py`（只用标准库）、`host/examples/ReadShm.cs`（`dotnet run ReadShm.cs`）
- C# 参考实现：`host/src/PowerTap.Contracts/ShmReader.cs`

## 1. 对象

| 项 | 值 |
|---|---|
| 名称 | `Global\PowerTap`（Windows 服务创建）；服务以控制台方式调试运行时为 `Local\PowerTap` |
| 大小 | 4096 字节 |
| 权限 | SYSTEM 完全控制；Everyone 只读；带低完整性标签，低完整性进程也能读 |
| 不支持 | AppContainer（UWP / 商店应用）进程 |
| 事件对象 | **没有**。读取方按自己的节奏轮询，用 `update_count` 判断有没有新数据。数据每 400 ms 更新一次 |

打开方式必须只申请读权限：

- Win32：`OpenFileMappingW(FILE_MAP_READ, FALSE, L"Global\\PowerTap")`，再 `MapViewOfFile(h, FILE_MAP_READ, 0, 0, 4096)`。
- C#：`MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read)`，再 `CreateViewAccessor(0, 4096, MemoryMappedFileAccess.Read)`。
- Python：用 ctypes 调上面的 Win32 函数。**不要用** `mmap.mmap(-1, 4096, tagname=...)`：它内部调用 `CreateFileMapping`，申请的权限超过只读，会报“拒绝访问”（已实测）。

打不开（`ERROR_FILE_NOT_FOUND`）说明后台服务没有运行。

## 2. 布局

所有字段小端、自然对齐（`#pragma pack(8)`）。头部在偏移 0，数据块从偏移 `header_size`（当前为 24）开始。

### 2.1 头部 `PowerTapShmHeader`（24 字节）

| 偏移 | 类型 | 字段 | 说明 |
|---|---|---|---|
| 0 | uint32 | magic | `0x50415450`（内存里依次是字节 `P T A P`） |
| 4 | uint16 | version | 1 |
| 6 | uint16 | header_size | 24；数据块从这里开始 |
| 8 | uint32 | total_size | 4096 |
| 12 | uint32 | seq | 序号锁，奇数表示写入方正在写 |
| 16 | uint64 | update_count | 写入次数；为 0 表示还没有任何数据 |

### 2.2 数据 `PowerTapShmData`（168 字节）

| 偏移 | 类型 | 字段 | 单位 | 说明 |
|---|---|---|---|---|
| 0 | int64 | pc_time_unix_ms | ms | PC 收到这条数据的时间（Unix 毫秒，UTC） |
| 8 | uint64 | device_uptime_ms | ms | 设备运行时长。走 BLE 时精度为 1 s |
| 16 | uint32 | device_seq | | 设备侧样本序号 |
| 20 | uint32 | flags | | 见 §3 |
| 24 | double | voltage_v | V | 电压有效值 |
| 32 | double | current_a | A | 电流有效值 |
| 40 | double | current_fast_a | A | 快速电流有效值 |
| 48 | double | power_w | W | 有功功率。固件取绝对值上报，方向见 flags bit6 |
| 56 | double | apparent_va | VA | 视在功率 S = V×I |
| 64 | double | power_factor | | PF = P/S；S 很小时为 0 |
| 72 | double | frequency_hz | Hz | 电网频率 |
| 80 | double | energy_wh | Wh | 设备累计电量（掉电不丢，可在设备上清零） |
| 88 | double | chip_temp_c | °C | ESP32-C3 芯片温度 |
| 96 | int32 | rssi_dbm | dBm | 设备的 WiFi STA 信号强度；设备没连上 WiFi 时为 0 |
| 100 | uint32 | status_raw | | BL0942 STATUS 寄存器。走 BLE 时只有低 8 位 |
| 104 | char[32] | fw_version | | 固件版本，UTF-8，以 NUL 结尾 |
| 136 | char[16] | ip | | 设备 IPv4，点分十进制，以 NUL 结尾 |
| 152 | uint8[6] | mac | | 设备 WiFi MAC，按书写顺序（高字节在前） |
| 158 | uint8[6] | ble_addr | | 设备 BLE 地址，按书写顺序（高字节在前） |
| 164 | | （填充） | | 4 字节，对齐到 8 |

设备信息字段（fw_version、ip、mac、ble_addr）来自设备的 `/api/info`、BLE Info 特征或配网时的 `powertap-info` 端点，可能比第一条读数晚到，此前为空或全 0。

## 3. flags

| 位 | 值 | 含义 |
|---|---|---|
| 0 | 0x01 | 在线：3 s 内收到过数据 |
| 1 | 0x02 | 链路 = 局域网（WebSocket） |
| 2 | 0x04 | 链路 = BLE |
| 3 | 0x08 | 继电器闭合 |
| 4 | 0x10 | 过流跳闸（用户手动合闸后清除） |
| 5 | 0x20 | 空载（BL0942 防潜动） |
| 6 | 0x40 | 功率反向 |
| 7 | 0x80 | 数据过期：超过 3 s 没有新数据 |

局域网和 BLE 都断开超过 3 s 时，服务清掉 bit0–bit2、置上 bit7，**读数保留最后一次的值，不清零**。收到新数据后 bit7 自动清除。

如果设备某一次没读到 BL0942（固件标记为无效样本），服务会更新序号、运行时长、继电器等状态位，测量值保留上一次的有效值。

## 4. 读取步骤（序号锁）

```
重复最多 N 次（建议 8）：
    s1 = header.seq                      // volatile 读
    若 s1 为奇数：写入方正在写，稍等后重试
    内存屏障
    复制数据块（从 header_size 开始，168 字节）和 update_count
    内存屏障
    s2 = header.seq
    若 s1 == s2：复制有效
        若 magic != 0x50415450 或 version != 1：格式不认识，放弃
        若 update_count == 0：还没有数据
        否则使用这份复制
```

- 写入方的顺序是：`seq` 加 1（变奇数）→ 写数据、`update_count` 加 1 → `seq` 再加 1（变偶数）。
- 只有一个写入方（服务），所以读取方永远不会看到写了一半的数据。
- 轮询间隔随意。想知道有没有新数据，比较 `update_count` 即可。服务每秒还会检查一次是否过期，置过期位时 `update_count` 也会加 1。
- 判断设备是否在线，看 flags bit0；也可以用 `pc_time_unix_ms` 和当前时间比较（服务停止后数据块可能还存在，但不再更新，这时只能靠时间判断）。

## 5. 版本规则

- `version` 只在布局不兼容时才增加。读取方遇到不认识的版本应放弃。
- 以后若只在数据块末尾追加字段，`version` 不变，`header_size` 不变；数据块剩余空间（4096 − 24 − 168）留给追加字段。
