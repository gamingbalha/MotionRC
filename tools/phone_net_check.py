"""Checks the phone app's network safety rules (protocol/PROTOCOL.md 2.3) from the PC, acting as a rig.

Uses only the STATUS packets the phone sends back, so it measures what the phone really does
over your real Wi-Fi: config push, throttle latch, network watchdog trip time, packet order,
rejecting a broken profile, takeover by another PC.

Usage (from the repo root, Python 3.8+, no extra packages):
    python tools/phone_net_check.py <phone ip> [--port 47100] [--profile profiles/default.json]

It sends small throttle values (15 %). If an ESP32 is connected to the phone it stops unless you
add --wheels-off-ground. Close the rig program first: this script takes over as the controller.
"""
import argparse
import json
import socket
import struct
import sys
import time

ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
ap.add_argument("phone")
ap.add_argument("--port", type=int, default=47100)
ap.add_argument("--profile", default="profiles/default.json")
ap.add_argument("--wheels-off-ground", action="store_true")
args = ap.parse_args()

PROFILE = json.dumps(json.load(open(args.profile, encoding="utf-8")), separators=(",", ":")).encode()
PHONE = (args.phone, args.port)
THR = 150  # 15 %, then capped again by the profile's max_throttle_pct on the ESP32
T0 = time.monotonic()
results = []


class Rig:
    def __init__(self):
        self.s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.s.bind(("0.0.0.0", 0))
        self.s.setblocking(False)
        self.seq = {1: 0, 2: 0, 3: 0}
        self.status = None
        self.pongs = []
        self.ping_sent = {}

    def hdr(self, t, seq=None):
        self.seq[t] += 1
        return b"RB" + bytes([1, t]) + struct.pack("<IQ", self.seq[t] if seq is None else seq,
                                                   int((time.monotonic() - T0) * 1e6))

    def control(self, st, th, br=0, seq=None):
        self.s.sendto(self.hdr(1, seq) + struct.pack("<hHHH", st, th, br, 0), PHONE)

    def config(self, cid, js):
        self.s.sendto(self.hdr(2) + struct.pack("<I", cid) + js, PHONE)

    def ping(self):
        self.s.sendto(self.hdr(3), PHONE)
        self.ping_sent[self.seq[3]] = time.monotonic()

    def pump(self):
        while True:
            try:
                d, _ = self.s.recvfrom(2048)
            except (BlockingIOError, ConnectionResetError):  # Windows reports ICMP errors here
                return
            if d[:3] != b"RB\x01":
                continue
            if d[3] == 5 and len(d) >= 48:
                f = struct.unpack_from("<BBBBIIIIHHIHB", d, 16)
                self.status = dict(state=f[0], usb=f[1], cid=f[4], rx=f[5], lost=f[6], old=f[7], esc_us=f[9],
                                   gap=f[11], rejected=bool(f[12] & 1), latched=bool(f[12] & 2), t=time.monotonic())
            elif d[3] == 4 and len(d) >= 28:
                ping_seq = struct.unpack_from("<I", d, 16)[0]
                if ping_seq in self.ping_sent:
                    self.pongs.append((time.monotonic() - self.ping_sent.pop(ping_seq)) * 1000)

    def drive(self, seconds, st, th, br=0, rate=100):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            self.control(st, th, br)
            self.pump()
            time.sleep(1 / rate)

    def wait_for(self, cond, timeout):
        end = time.monotonic() + timeout
        while time.monotonic() < end and not cond(self.status):
            self.pump()
            time.sleep(0.002)
        return cond(self.status)


def check(name, ok, detail=""):
    results.append(ok)
    print(("PASS " if ok else "FAIL ") + name + (f"  ({detail})" if detail else ""))


def short(s):
    return {k: v for k, v in s.items() if k != "t"} if s else s


rig = Rig()
rig.drive(0.3, 0, 0)
check("CONTROL before any CONFIG gets no answer", rig.status is None)

t_cfg = time.monotonic()
rig.config(0x12345678, PROFILE)
ok = rig.wait_for(lambda s: s is not None, 2)
if not ok:
    print(f"No answer from {PHONE[0]}:{PHONE[1]}. Is the app running, the IP right, the firewall open?")
    sys.exit(1)
s = rig.status
check("profile accepted", s["cid"] == 0x12345678 and not s["rejected"],
      f"first status after {(s['t'] - t_cfg) * 1000:.0f} ms")
if s["usb"] and not args.wheels_off_ground:
    print("An ESP32 is connected: this test moves the throttle. Lift the wheels, then add --wheels-off-ground.")
    sys.exit(1)
check("no controller yet, throttle latched", s["state"] == 0 and s["latched"], short(s))

rig.drive(0.5, 100, THR)
check("pedal held at start: driving, throttle latched", rig.status["state"] == 1 and rig.status["latched"], short(rig.status))
rig.drive(0.3, 100, 0)
check("pedal released: latch cleared", not rig.status["latched"], short(rig.status))
rig.drive(0.3, 100, THR)
check("throttle passes", rig.status["state"] == 1 and not rig.status["latched"], short(rig.status))

for _ in range(20):
    rig.ping()
    rig.drive(0.05, 100, THR)
p = rig.pongs
check("ping answered", len(p) >= 15,
      f"{len(p)}/20, RTT min/avg/max {min(p):.1f}/{sum(p) / len(p):.1f}/{max(p):.1f} ms" if p else "none")

# Network watchdog: stop sending, as if the PC or the Wi-Fi died.
t_stop = time.monotonic()
rig.wait_for(lambda s: s["state"] == 2, 2)
trip = (rig.status["t"] - t_stop) * 1000
check("network timeout: neutral and latched", rig.status["state"] == 2 and rig.status["latched"],
      f"reported {trip:.0f} ms after the last packet (timeout + up to 100 ms status interval + Wi-Fi)"
      + (f", ESC {rig.status['esc_us']} us" if rig.status["usb"] else ""))

rig.drive(0.4, 0, THR)
check("link back, pedal held: throttle stays latched", rig.status["state"] == 1 and rig.status["latched"], short(rig.status))
rig.drive(0.2, 0, 0)
check("link back, pedal released: latch cleared", not rig.status["latched"], short(rig.status))

before = dict(rig.status)
base = rig.seq[1]
rig.control(0, 0, seq=base + 5)  # 4 sequence numbers skipped
rig.control(0, 0, seq=base + 3)  # arrives late
rig.seq[1] = base + 5
rig.drive(0.3, 0, 0)
check("lost and late packets counted", rig.status["lost"] - before["lost"] == 4 and rig.status["old"] - before["old"] == 1,
      f"lost +{rig.status['lost'] - before['lost']}, late +{rig.status['old'] - before['old']}")

rig.config(0x0BAD, b'{"name": "broken"}')
rig.drive(0.3, 0, 0)
check("broken profile rejected, old one kept", rig.status["rejected"] and rig.status["cid"] == 0x12345678, short(rig.status))
rig.config(0x12345678, PROFILE)
rig.drive(0.3, 0, 0)

other = Rig()
other.config(0x22222222, PROFILE)
other.wait_for(lambda s: s is not None, 1)
rig.drive(0.3, 0, THR)  # the old controller keeps sending
other.wait_for(lambda s: False, 0.2)
s = other.status
check("new PC takes over, old one ignored", s is not None and s["cid"] == 0x22222222 and s["rx"] == 0 and s["state"] == 0,
      short(s))

print(f"\n{sum(results)}/{len(results)} passed. The phone now waits for a controller (rig program).")
sys.exit(0 if all(results) else 1)
