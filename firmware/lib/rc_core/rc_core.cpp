#include "rc_core.h"

#include <string.h>

namespace rc {

namespace {

int hexValue(char c) {
  if (c >= '0' && c <= '9') return c - '0';
  if (c >= 'A' && c <= 'F') return c - 'A' + 10;
  if (c >= 'a' && c <= 'f') return c - 'a' + 10;
  return -1;
}

bool inRange(long v, long lo, long hi) { return v >= lo && v <= hi; }

// Reads 4 values (min, center, max, reverse) starting at v.
bool readChannel(const long* v, uint16_t hz, Channel& ch) {
  const long period_us = 1000000L / hz;
  if (!inRange(v[0], 500, 2500) || !inRange(v[1], 500, 2500) || !inRange(v[2], 500, 2500)) return false;
  if (!(v[0] < v[1] && v[1] < v[2])) return false;
  if (v[2] >= period_us) return false;  // the pulse must fit in one period
  if (!inRange(v[3], 0, 1)) return false;
  ch = {static_cast<uint16_t>(v[0]), static_cast<uint16_t>(v[1]), static_cast<uint16_t>(v[2]), v[3] == 1};
  return true;
}

bool sameChannel(const Channel& a, const Channel& b) {
  return a.min_us == b.min_us && a.center_us == b.center_us && a.max_us == b.max_us && a.reverse == b.reverse;
}

// Compares every value, not just the id: a 16 bit id can collide when values change.
bool sameConfig(const Config& a, const Config& b) {
  return a.id == b.id && a.hz == b.hz && a.arm_ms == b.arm_ms && a.wd_ms == b.wd_ms && sameChannel(a.steer, b.steer) &&
         sameChannel(a.esc, b.esc) && a.esc_mode == b.esc_mode && a.max_thr_pct == b.max_thr_pct;
}

int32_t escInput(const Command& c, const Config& cfg) {
  if (c.brake > 0) return -static_cast<int32_t>(c.brake);  // brake wins
  if (c.full_range) return c.throttle;
  return static_cast<int32_t>(c.throttle) * cfg.max_thr_pct / 100;
}

}  // namespace

uint8_t checksum(const char* s, size_t n) {
  uint8_t cs = 0;
  for (size_t i = 0; i < n; i++) cs ^= static_cast<uint8_t>(s[i]);
  return cs;
}

size_t finishLine(char* buf, size_t cap, size_t len) {
  if (len + 5 > cap) return 0;  // "*XX\n" plus the terminating 0
  static const char kHex[] = "0123456789ABCDEF";
  const uint8_t cs = checksum(buf, len);
  buf[len++] = '*';
  buf[len++] = kHex[cs >> 4];
  buf[len++] = kHex[cs & 0x0F];
  buf[len++] = '\n';
  buf[len] = 0;
  return len;
}

Parsed parseLine(const char* line) {
  Parsed p{};
  p.type = Msg::Invalid;
  p.err = kErrFormat;
  p.letter = line[0];

  size_t n = strlen(line);
  if (n > 0 && line[n - 1] == '\r') n--;

  // Checksum: "*XX" must be the last 3 characters.
  const char* star = static_cast<const char*>(memchr(line, '*', n));
  if (star == nullptr || (line + n) - star != 3) {
    p.err = kErrChecksum;
    return p;
  }
  const int hi = hexValue(star[1]);
  const int lo = hexValue(star[2]);
  if (hi < 0 || lo < 0 || checksum(line, star - line) != ((hi << 4) | lo)) {
    p.err = kErrChecksum;
    return p;
  }
  if (star == line) return p;  // no type letter

  // Fields: ",<int>" repeated. Only plain decimal integers are accepted.
  long v[16];
  int count = 0;
  const char* s = line + 1;
  while (s < star) {
    if (*s != ',' || count >= 16) return p;
    s++;
    const bool neg = (s < star && *s == '-');
    if (neg) s++;
    if (s >= star || *s < '0' || *s > '9') return p;
    long val = 0;
    int digits = 0;
    while (s < star && *s >= '0' && *s <= '9') {
      val = val * 10 + (*s - '0');
      s++;
      if (++digits > 6) return p;
    }
    v[count++] = neg ? -val : val;
  }

  p.err = kErrRange;
  switch (p.letter) {
    case 'V':
      if (count != 0) break;
      p.type = Msg::Version;
      break;

    case 'P':
      if (count != 1) break;
      if (!inRange(v[0], 0, 65535)) return p;
      p.ping_id = static_cast<uint16_t>(v[0]);
      p.type = Msg::Ping;
      break;

    case 'C':
      if (count != 4) break;
      if (!inRange(v[0], -1000, 1000) || !inRange(v[1], 0, 1000) || !inRange(v[2], 0, 1000) || !inRange(v[3], 0, 1)) return p;
      p.command = {static_cast<int16_t>(v[0]), static_cast<uint16_t>(v[1]), static_cast<uint16_t>(v[2]), v[3] == 1};
      p.type = Msg::Command;
      break;

    case 'K': {
      if (count != 14) break;
      Config& c = p.config;
      if (!inRange(v[0], 1, 65535) || !inRange(v[1], 40, 400) || !inRange(v[2], 0, 10000) ||
          !inRange(v[3], 50, 2000) || !inRange(v[13], 0, 100) || !inRange(v[12], 0, 255)) {
        return p;
      }
      c.id = static_cast<uint16_t>(v[0]);
      c.hz = static_cast<uint16_t>(v[1]);
      c.arm_ms = static_cast<uint16_t>(v[2]);
      c.wd_ms = static_cast<uint16_t>(v[3]);
      if (!readChannel(&v[4], c.hz, c.steer) || !readChannel(&v[8], c.hz, c.esc)) return p;
      if (v[12] != 0) {
        p.err = kErrUnsupported;
        return p;
      }
      c.esc_mode = 0;
      c.max_thr_pct = static_cast<uint8_t>(v[13]);
      p.type = Msg::Config;
      break;
    }

    default:
      break;
  }
  if (p.type == Msg::Invalid) {
    p.err = kErrFormat;  // unknown letter or wrong field count
  } else {
    p.err = kOk;
  }
  return p;
}

uint16_t mapChannel(const Channel& ch, int32_t f) {
  if (f > 1000) f = 1000;
  if (f < -1000) f = -1000;
  if (ch.reverse) f = -f;
  const int32_t c = ch.center_us;
  const int32_t us = f >= 0 ? c + f * (ch.max_us - c) / 1000 : c + f * (c - ch.min_us) / 1000;
  return static_cast<uint16_t>(us);
}

uint32_t pulseToDuty(uint16_t us, uint16_t hz, uint8_t bits) {
  // 64 bit: 2500 µs * 400 Hz * 2^14 does not fit in 32 bits.
  return static_cast<uint32_t>((static_cast<uint64_t>(us) * hz * (1ULL << bits) + 500000ULL) / 1000000ULL);
}

bool Core::applyConfig(const Config& c, uint32_t now_ms) {
  if (state_ != State::Idle && sameConfig(c, cfg_)) return false;
  cfg_ = c;
  if (state_ == State::Idle) {
    state_ = State::Arming;
    arm_start_ms_ = now_ms;
  } else if (state_ == State::Active) {
    state_ = State::Locked;  // new calibration: require throttle 0 again
  }
  update(now_ms);
  return true;
}

void Core::onCommand(const Command& c, uint32_t now_ms) {
  if (state_ == State::Idle) return;  // no calibration yet, nothing to drive
  cmd_ = c;
  fresh_cmd_ = true;
  ever_cmd_ = true;
  last_cmd_ms_ = now_ms;
  update(now_ms);
}

uint16_t Core::commandAgeMs(uint32_t now_ms) const {
  if (!ever_cmd_) return 65535;
  const uint32_t age = now_ms - last_cmd_ms_;
  return age > 65535 ? 65535 : static_cast<uint16_t>(age);
}

void Core::update(uint32_t now_ms) {
  if (state_ == State::Idle) return;  // outputs stay 0 (no pulses)

  if (fresh_cmd_ && now_ms - last_cmd_ms_ >= cfg_.wd_ms) fresh_cmd_ = false;
  const bool fresh = fresh_cmd_;

  switch (state_) {
    case State::Arming:
      if (now_ms - arm_start_ms_ >= cfg_.arm_ms) state_ = State::Locked;
      break;
    case State::Locked:
      if (!fresh) {
        state_ = State::Failsafe;
      } else if (cmd_.throttle == 0) {
        state_ = State::Active;
      }
      break;
    case State::Active:
      if (!fresh) state_ = State::Failsafe;
      break;
    case State::Failsafe:
      if (fresh) state_ = State::Locked;
      break;
    case State::Idle:
      break;
  }

  const bool steer_live = fresh && state_ != State::Failsafe;
  steer_us_ = steer_live ? mapChannel(cfg_.steer, cmd_.steer) : cfg_.steer.center_us;
  esc_us_ = (fresh && state_ == State::Active) ? mapChannel(cfg_.esc, escInput(cmd_, cfg_)) : cfg_.esc.center_us;
}

}  // namespace rc
