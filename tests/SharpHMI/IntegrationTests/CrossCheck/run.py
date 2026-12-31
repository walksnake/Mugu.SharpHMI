"""独立端持有预期值，生产驱动只知道回环端口和场景名。"""
import asyncio
import ctypes
import json
import logging
import socket
import subprocess
import sys
import time
from pathlib import Path

from pymodbus.client import ModbusTcpClient
from snap7.server import Server as SnapServer
from snap7.type import SrvArea
from virtual_plc import FaultPlan, Memory, Server
from ua_peer import test_ua

ROOT = Path(sys.argv[1]).resolve()
EXE = ROOT / "build/bin/CrossCheck/release/CrossCheck.dll"
HOST = "127.0.0.1"
INITIAL = [0x1234, 0xFFFE, 0, 0x3FA0, 0x3344, 0x1122]
FINAL = [0xABCD, 0xFFFE, 0, 0xC060, 0x7788, 0x5566]


def free_port(kind=socket.SOCK_STREAM):
    """不占用设备默认端口，端口竞争时让场景明确失败。"""
    with socket.socket(socket.AF_INET, kind) as probe:
        probe.bind((HOST, 0))
        return probe.getsockname()[1]


def run(mode, port, *options):
    """独立进程有硬超时，超时后不重新发写请求。"""
    result = subprocess.run(["dotnet", str(EXE), mode, str(port), *options],
                            cwd=ROOT, timeout=25, capture_output=True, encoding="utf-8", errors="replace")
    if result.returncode:
        raise RuntimeError(result.stdout + result.stderr)
    if mode == "Ads":
        return json.loads(result.stdout)


def check(actual, expected):
    """禁用 Python 断言优化也不能绕过服务端校验。"""
    if actual != expected:
        raise ValueError(f"服务端收到 {actual}，预期 {expected}")
    return actual


def siemens():
    """直接读取注册给原生 Snap7 的两块内存，检查相邻位和未写区域。"""
    db, flags = (ctypes.c_ubyte * 128)(), (ctypes.c_ubyte * 32)()
    db[2:11], flags[4] = bytes.fromhex("1234 FFFE 3FA00000 A5"), 0x82
    port, server = free_port(), SnapServer()
    server.register_area(SrvArea.DB, 1, db)
    server.register_area(SrvArea.MK, 0, flags)
    server.start_to(HOST, tcp_port=port)
    try:
        run("S7", port)
        check(bytes(db), bytes(2) + bytes.fromhex("ABCD FFFE C0600000 25") + bytes(117))
        check(bytes(flags), bytes(4) + bytes([0x8A]) + bytes(27))
        return {"DB1": bytes(db[2:11]).hex(), "M4": flags[4]}
    finally:
        server.stop()


def mitsubishi(frame, profile):
    """两个系列由 VirtualPLC 自己解释设备号与帧格式。"""
    memory = Memory(profile)
    memory.write_words("D", 100, INITIAL)
    memory.write_bits("M", 17, [1, 0, 1])
    memory.write_bits("X", 26, [1])
    with Server(host=HOST, port=0, profile=profile, memory=memory) as server:
        run("MC", server.address[1], frame, "IqR" if profile == "iQ-R" else "QCompatible")
        return {"D100": check(list(memory.read_words("D", 100, 6)), FINAL),
                "M17": check(list(memory.read_bits("M", 17, 3)), [1, 1, 1])}


def lost_reply():
    """用服务端内置故障注入模拟写成后断线，统计读、写、重连读共三次操作。"""
    memory = Memory("iQ-R")
    memory.write_words("D", 100, INITIAL)
    faults = FaultPlan([{"match": {"command": 0x1401}, "action": {"type": "close_before_response"}}])
    responses = []

    def observe(data):
        """只统计处理完成的请求，字节原样交还。"""
        responses.append(len(data))
        return data

    with Server(host=HOST, port=0, profile="iQ-R", memory=memory, fault_plan=faults,
                tcp_metrics=True, response_hook=observe) as server:
        run("Lost", server.address[1])
        return {"D100": check(list(memory.read_words("D", 100, 2)), [0xABCD, 0xFFFE]),
                "connections": check(server.get_tcp_metrics()["accepted"], 2),
                "requests": check(len(responses), 3)}


def configuration(tcp, udp):
    """两个服务共用同一内存，W 区与 DM 区物理分离，CIO 故意不映射。"""
    return f"""[[device]]
name="lab"
[[server]]
name="mb"
protocol="modbus-tcp"
device="lab"
bind="{HOST}"
port={tcp}
[[server]]
name="fins"
protocol="fins-udp"
device="lab"
bind="{HOST}"
port={udp}
node=20
[[server.map]]
device="DM"
kind="words"
offset=0
count=500
[[server.map]]
device="W"
kind="words"
offset=1000
count=100
"""


def ready(process, port):
    """仅在启动阶段短暂等待本次创建的本地服务。"""
    for _ in range(50):
        if process.poll() is not None:
            raise RuntimeError("moz 启动失败，请查看场景日志")
        with socket.socket() as probe:
            probe.settimeout(0.1)
            if probe.connect_ex((HOST, port)) == 0:
                return
        time.sleep(0.08)
    raise TimeoutError("moz 未就绪")


def success(response):
    """拒绝把预置失败解释为驱动故障。"""
    if response.isError():
        raise IOError(str(response))
    return response


def verify_memory(client, mode, port):
    """通过 PyModbus 复查 FINS 位操作后的完整字及跨字相邻位。"""
    success(client.write_registers(100, INITIAL))
    success(client.write_registers(1020, [0x4005, 1]))
    success(client.write_coils(17, [True, False, True]))
    run(mode, port)
    words = success(client.read_holding_registers(100, count=6)).registers
    flags = success(client.read_holding_registers(1020, count=2)).registers
    coils = success(client.read_coils(17, count=3)).bits[:3]
    fins = mode == "Fins"
    return {"D100": check(words, FINAL if fins else [0xABCD, 0xFFFE, 0, 0x3FA0, 0x7788, 0x5566]),
            "W20": check(flags, [0xC005 if fins else 0x4005, 1]),
            "Coil17": check(coils, [True, not fins, True])}


def moz(mode):
    """每个场景重新启动原版 moz，避免共享上次的写入结果。"""
    tcp, udp = free_port(), free_port(socket.SOCK_DGRAM)
    config = ROOT / f"{mode}.toml"
    config.write_text(configuration(tcp, udp), encoding="utf-8", newline="\n")
    with config.with_suffix(".log").open("wb") as log:
        process = subprocess.Popen(["dotnet", "moz/moz.dll", config.name], cwd=ROOT,
                                   stdout=log, stderr=subprocess.STDOUT)
        try:
            ready(process, tcp)
            with ModbusTcpClient(HOST, port=tcp, retries=0, timeout=2) as client:
                return verify_memory(client, mode, udp if mode == "Fins" else tcp)
        finally:
            process.terminate()
            process.wait(timeout=5)


def main():
    """汇总各项证据，任一失败均以非零码退出。"""
    cases = {"S7": siemens, "Fins": lambda: moz("Fins"), "Modbus": lambda: moz("Modbus")}
    cases["Ua"] = lambda: asyncio.run(test_ua(run, free_port(), EXE))
    cases["Ads"] = lambda: run("Ads", free_port())
    cases["Lost"] = lost_reply
    for frame in ("3E", "4E"):
        for profile in ("Q", "iQ-R"):
            cases[f"{frame}-{profile}"] = lambda f=frame, p=profile: mitsubishi(f, p)
    evidence = {}
    for name in sys.argv[2:] or cases:
        try:
            evidence[name] = {"passed": True, "actual": cases[name]()}
            logging.info("%s 通过", name)
        except Exception as error:
            evidence[name] = {"passed": False, "error": str(error)}
            logging.exception("%s 失败", name)
    (ROOT / "evidence.json").write_text(json.dumps(evidence, indent=2, ensure_ascii=False),
                                        encoding="utf-8", newline="\n")
    return int(any(not item["passed"] for item in evidence.values()))


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO)
    logging.getLogger("snap7").setLevel(logging.WARNING)
    sys.exit(main())
