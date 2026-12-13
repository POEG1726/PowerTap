"""Generate reference protocomm request bytes with ESP-IDF's own generated protobuf modules.

Run with the ESP-IDF Python environment (it has the protobuf package):

    C:\\Espressif\\tools\\python\\v5.5.4\\venv\\Scripts\\python.exe make_golden.py [IDF_PATH]

The messages are built exactly like tools/esp_prov does for security 0 over BLE, and written to golden.json next to
this script as lowercase hex.
"""
import json
import os
import sys

idf = sys.argv[1] if len(sys.argv) > 1 else os.environ.get('IDF_PATH', r'C:\Espressif\v5.5.4\esp-idf')
sys.path.insert(0, os.path.join(idf, 'components', 'protocomm', 'python'))
sys.path.insert(0, os.path.join(idf, 'components', 'wifi_provisioning', 'python'))

import sec0_pb2  # noqa: E402
import session_pb2  # noqa: E402
import wifi_config_pb2  # noqa: E402
import wifi_scan_pb2  # noqa: E402


def session_command():
    # esp_prov security/security0.py setup0_request()
    req = session_pb2.SessionData()
    req.sec_ver = 0
    req.sec0.sc.MergeFrom(sec0_pb2.S0SessionCmd())
    return req.SerializeToString()


def scan_start():
    # esp_prov prov/wifi_scan.py scan_start_request(): BLE uses group_channels=0
    cmd = wifi_scan_pb2.WiFiScanPayload()
    cmd.msg = wifi_scan_pb2.TypeCmdScanStart
    cmd.cmd_scan_start.blocking = True
    cmd.cmd_scan_start.passive = False
    cmd.cmd_scan_start.group_channels = 0
    cmd.cmd_scan_start.period_ms = 120
    return cmd.SerializeToString()


def scan_status():
    cmd = wifi_scan_pb2.WiFiScanPayload()
    cmd.msg = wifi_scan_pb2.TypeCmdScanStatus
    return cmd.SerializeToString()


def scan_result(index, count):
    cmd = wifi_scan_pb2.WiFiScanPayload()
    cmd.msg = wifi_scan_pb2.TypeCmdScanResult
    cmd.cmd_scan_result.start_index = index
    cmd.cmd_scan_result.count = count
    return cmd.SerializeToString()


def set_config(ssid, passphrase):
    # esp_prov prov/wifi_prov.py config_set_config_request()
    cmd = wifi_config_pb2.WiFiConfigPayload()
    cmd.msg = wifi_config_pb2.TypeCmdSetConfig
    cmd.cmd_set_config.ssid = ssid.encode('utf-8')
    cmd.cmd_set_config.passphrase = passphrase.encode('utf-8')
    return cmd.SerializeToString()


def apply_config():
    cmd = wifi_config_pb2.WiFiConfigPayload()
    cmd.msg = wifi_config_pb2.TypeCmdApplyConfig
    return cmd.SerializeToString()


def get_status():
    cmd = wifi_config_pb2.WiFiConfigPayload()
    cmd.msg = wifi_config_pb2.TypeCmdGetStatus
    cmd.cmd_get_status.MergeFrom(wifi_config_pb2.CmdGetStatus())
    return cmd.SerializeToString()


golden = {
    'session_command': session_command().hex(),
    'scan_start': scan_start().hex(),
    'scan_status': scan_status().hex(),
    'scan_result_0_4': scan_result(0, 4).hex(),
    'scan_result_4_2': scan_result(4, 2).hex(),
    'set_config': set_config('TestAP', 'password123').hex(),
    'apply_config': apply_config().hex(),
    'get_status': get_status().hex(),
}

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'golden.json')
with open(out, 'w', encoding='utf-8', newline='\n') as f:
    json.dump(golden, f, indent=2)
    f.write('\n')
print(json.dumps(golden, indent=2))
